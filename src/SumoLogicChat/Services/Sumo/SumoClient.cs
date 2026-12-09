using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SumoLogicChat.Services.Sumo;

public sealed class SumoException : Exception
{
    public HttpStatusCode? Status { get; }
    public SumoException(string message, HttpStatusCode? status = null) : base(message) { Status = status; }
}

public sealed class SumoSearchResult
{
    public string JobId { get; set; } = "";
    public string State { get; set; } = "";
    public long MessageCount { get; set; }
    public long RecordCount { get; set; }
    public bool Partial { get; set; }
    public List<Dictionary<string, string>> Messages { get; } = new();
    public List<Dictionary<string, string>> Records { get; } = new();
    public List<string> Warnings { get; } = new();
}

public static class TimeSpec
{
    private static readonly Regex Relative = new(@"^(?:now\s*)?-\s*(\d+)\s*(s|m|h|d|w)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Parses "now", "-30d", "-2h", ISO-8601 (UTC assumed when no offset) or epoch milliseconds.</summary>
    public static bool TryParse(string? text, DateTimeOffset now, out DateTimeOffset result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.Equals("now", StringComparison.OrdinalIgnoreCase)) { result = now; return true; }

        var m = Relative.Match(text);
        if (m.Success)
        {
            var n = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            result = m.Groups[2].Value.ToLowerInvariant() switch
            {
                "s" => now.AddSeconds(-n),
                "m" => now.AddMinutes(-n),
                "h" => now.AddHours(-n),
                "d" => now.AddDays(-n),
                _ => now.AddDays(-7 * n)
            };
            return true;
        }

        if (text.All(char.IsDigit) && text.Length >= 12 && long.TryParse(text, out var ms))
        {
            result = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            return true;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
    }
}

public static class SumoLinks
{
    /// <summary>Builds a deep link that opens the same query and time window in the Sumo Logic web UI.</summary>
    public static string Search(string apiBase, string query, DateTimeOffset from, DateTimeOffset to)
    {
        var host = new Uri(apiBase).Host;
        if (host.StartsWith("api.", StringComparison.OrdinalIgnoreCase)) host = "service." + host[4..];
        return $"https://{host}/ui/#/search/create?query={Uri.EscapeDataString(query)}" +
               $"&startTime={from.ToUnixTimeMilliseconds()}&endTime={to.ToUnixTimeMilliseconds()}";
    }
}

/// <summary>Minimal Sumo Logic Search Job API client (access id/key basic auth, cookie affinity, region redirects).</summary>
public sealed class SumoClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _auth;

    public string BaseUrl { get; private set; }

    public SumoClient(string apiBase, string accessId, string accessKey)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = new CookieContainer()
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
        BaseUrl = NormalizeBase(apiBase);
        _auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{accessId}:{accessKey}"));
    }

    public static string NormalizeBase(string? apiBase)
    {
        var b = (apiBase ?? "").Trim();
        if (b.Length == 0) b = DefaultApiBase;
        if (!b.Contains("://")) b = "https://" + b;

        // Accepts anything copied from the browser (e.g. https://service.au.sumologic.com/home):
        // keep only scheme + host, and turn the login host "service.*" into the API host "api.*".
        if (!Uri.TryCreate(b, UriKind.Absolute, out var uri)) return b.TrimEnd('/');
        var host = uri.Host;
        if (host.StartsWith("service.", StringComparison.OrdinalIgnoreCase)) host = "api." + host["service.".Length..];
        return $"{uri.Scheme}://{host}" + (uri.IsDefaultPort ? "" : $":{uri.Port}");
    }

    public const string DefaultApiBase = "https://api.au.sumologic.com";

    public async Task<string> TestAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var id = await CreateJobAsync("* | limit 1", now.AddMinutes(-15), now, ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            string state = "";
            while (DateTime.UtcNow < deadline)
            {
                var st = await GetAsync($"/api/v1/search/jobs/{id}", ct);
                state = st?["state"]?.GetValue<string>() ?? "";
                if (state.StartsWith("DONE", StringComparison.OrdinalIgnoreCase) || state == "CANCELLED") break;
                await Task.Delay(1000, ct);
            }
            return $"Authenticated against {BaseUrl}. Test search job finished with state '{state}'.";
        }
        finally { await DeleteJobQuietly(id); }
    }

    public async Task<SumoSearchResult> SearchAsync(string query, DateTimeOffset from, DateTimeOffset to,
        int maxResults, bool oldestFirst, int timeoutSeconds, Action<string>? progress, CancellationToken ct)
    {
        maxResults = Math.Clamp(maxResults, 1, 1000);
        var result = new SumoSearchResult();
        var id = await CreateJobAsync(query, from, to, ct);
        result.JobId = id;
        progress?.Invoke($"Search job created on {new Uri(BaseUrl).Host}; waiting for Sumo Logic to scan the logs…");
        try
        {
            var started = DateTime.UtcNow;
            var delay = 1000;
            JsonNode? st;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                st = await GetAsync($"/api/v1/search/jobs/{id}", ct);
                result.State = st?["state"]?.GetValue<string>() ?? "";
                result.MessageCount = st?["messageCount"]?.GetValue<long>() ?? 0;
                result.RecordCount = st?["recordCount"]?.GetValue<long>() ?? 0;
                progress?.Invoke($"Sumo search {result.State.ToLowerInvariant()}… {result.MessageCount:N0} messages matched so far");

                if (result.State.StartsWith("DONE", StringComparison.OrdinalIgnoreCase)) break;
                if (result.State is "CANCELLED" or "FORCE PAUSED")
                    throw new SumoException($"Search job ended in state {result.State}.");
                if ((DateTime.UtcNow - started).TotalSeconds > timeoutSeconds)
                {
                    result.Partial = true;
                    break;
                }
                await Task.Delay(delay, ct);
                delay = Math.Min(delay + 500, 3000);
            }

            if (st?["pendingErrors"] is JsonArray errs)
                foreach (var e in errs) result.Warnings.Add("Error: " + e?.ToString());
            if (st?["pendingWarnings"] is JsonArray warns)
                foreach (var w in warns) result.Warnings.Add("Warning: " + w?.ToString());

            if (result.RecordCount > 0)
            {
                var n = (int)Math.Min(maxResults, result.RecordCount);
                progress?.Invoke($"Downloading {n:N0} of {result.RecordCount:N0} result rows…");
                var json = await GetAsync($"/api/v1/search/jobs/{id}/records?offset=0&limit={n}", ct);
                if (json?["records"] is JsonArray recs)
                    foreach (var r in recs) result.Records.Add(ToDictionary(r?["map"]));
            }
            else if (result.MessageCount > 0)
            {
                var n = (int)Math.Min(maxResults, result.MessageCount);
                progress?.Invoke($"Downloading {n:N0} of {result.MessageCount:N0} matching log messages…");
                // Messages come back newest-first; for "oldest first" fetch the tail of the range.
                var offset = oldestFirst ? Math.Max(0, result.MessageCount - n) : 0;
                var json = await GetAsync($"/api/v1/search/jobs/{id}/messages?offset={offset}&limit={n}", ct);
                if (json?["messages"] is JsonArray msgs)
                    foreach (var m in msgs) result.Messages.Add(ToDictionary(m?["map"]));

                result.Messages.Sort((a, b) =>
                {
                    long.TryParse(a.GetValueOrDefault("_messagetime"), out var ta);
                    long.TryParse(b.GetValueOrDefault("_messagetime"), out var tb);
                    return oldestFirst ? ta.CompareTo(tb) : tb.CompareTo(ta);
                });
            }
            return result;
        }
        finally { await DeleteJobQuietly(id); }
    }

    private static Dictionary<string, string> ToDictionary(JsonNode? map)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (map is JsonObject o)
            foreach (var kv in o) d[kv.Key] = kv.Value?.ToString() ?? "";
        return d;
    }

    private async Task<string> CreateJobAsync(string query, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var body = new
        {
            query,
            from = from.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            to = to.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            timeZone = "UTC",
            byReceiptTime = false
        };
        var json = await SendAsync(HttpMethod.Post, "/api/v1/search/jobs", body, ct);
        var id = json?["id"]?.GetValue<string>();
        if (string.IsNullOrEmpty(id)) throw new SumoException("Sumo Logic did not return a search job id.");
        return id;
    }

    private async Task DeleteJobQuietly(string id)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SendAsync(HttpMethod.Delete, $"/api/v1/search/jobs/{id}", null, cts.Token);
        }
        catch { /* best effort */ }
    }

    private Task<JsonNode?> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var redirects = 0;
            HttpStatusCode status;
            string text;
            TimeSpan? retryAfter;
            while (true)
            {
                using var req = new HttpRequestMessage(method, BaseUrl + path);
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", _auth);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (body != null)
                    req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

                using var resp = await _http.SendAsync(req, ct);
                var code = (int)resp.StatusCode;
                if (code is 301 or 302 or 307 or 308 && resp.Headers.Location is { } loc && redirects++ < 3)
                {
                    // Wrong deployment: Sumo redirects to the right regional endpoint. Follow it and remember it.
                    var uri = loc.IsAbsoluteUri ? loc : new Uri(new Uri(BaseUrl), loc);
                    BaseUrl = uri.GetLeftPart(UriPartial.Authority);
                    continue;
                }
                status = resp.StatusCode;
                text = await resp.Content.ReadAsStringAsync(ct);
                retryAfter = resp.Headers.RetryAfter?.Delta;
                break;
            }

            if (status == HttpStatusCode.TooManyRequests && attempt < 5)
            {
                await Task.Delay(retryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
                continue;
            }

            if ((int)status is >= 200 and < 300)
                return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);

            throw new SumoException(ExplainError(status, text), status);
        }
    }

    private static string ExplainError(HttpStatusCode status, string body)
    {
        string detail = body;
        try
        {
            var j = JsonNode.Parse(body);
            var msg = j?["message"]?.ToString();
            var d = j?["detail"]?.ToString();
            if (!string.IsNullOrWhiteSpace(msg)) detail = string.IsNullOrWhiteSpace(d) ? msg : $"{msg} - {d}";
        }
        catch { }
        if (detail.Length > 600) detail = detail[..600] + "…";
        var hint = status switch
        {
            HttpStatusCode.Unauthorized => " Check the Access ID/Key and that the API endpoint matches your Sumo Logic deployment.",
            HttpStatusCode.Forbidden => " The access key may lack the 'View/Run Search' role capability.",
            _ => ""
        };
        return $"Sumo Logic API returned {(int)status} {status}: {detail}{hint}";
    }

    public void Dispose() => _http.Dispose();
}

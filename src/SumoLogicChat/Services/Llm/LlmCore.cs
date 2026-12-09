using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using SumoLogicChat.Models;

namespace SumoLogicChat.Services.Llm;

public sealed class LlmException : Exception
{
    public LlmException(string message) : base(message) { }
}

public sealed record ToolDef(string Name, string Description, JsonObject Schema);

public sealed class LlmResponse
{
    public string Text { get; set; } = "";
    public List<ToolCall> ToolCalls { get; } = new();
}

public interface ILlmClient
{
    string ProviderName { get; }
    string Model { get; }
    Task<LlmResponse> CompleteAsync(string system, IReadOnlyList<ChatMessage> history, IReadOnlyList<ToolDef> tools, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);
}

internal static class Http
{
    public static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static async Task<JsonNode> SendJsonAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = make();
            using var resp = await Client.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
                return JsonNode.Parse(body) ?? throw new LlmException("Empty response from the AI provider.");

            var code = (int)resp.StatusCode;
            if ((code == 429 || code >= 500) && attempt < 3 && !body.Contains("insufficient_quota"))
            {
                await Task.Delay(resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
                continue;
            }
            throw new LlmException($"AI provider returned {code} {resp.StatusCode}: {ExtractError(body)}");
        }
    }

    public static StringContent JsonBody(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    private static string ExtractError(string body)
    {
        try
        {
            var j = JsonNode.Parse(body);
            var m = j?["error"]?["message"]?.ToString() ?? j?["error"]?.ToString() ?? j?["message"]?.ToString();
            if (!string.IsNullOrWhiteSpace(m)) return m;
        }
        catch { }
        return body.Length > 600 ? body[..600] + "…" : body;
    }
}

/// <summary>Builds the right client for a provider using the key stored in a Windows environment variable.</summary>
public static class LlmFactory
{
    public static ILlmClient Create(string provider, ProviderSettings ps)
    {
        var key = SecretResolver.Get(ps.KeyVar)
            ?? throw new InvalidOperationException(
                $"Environment variable '{ps.KeyVar}' for {provider} is not set. Open Settings and enter the variable name that holds your API key.");

        if (string.IsNullOrWhiteSpace(ps.Model))
            throw new InvalidOperationException(provider == Providers.Azure
                ? "Enter the Azure OpenAI deployment name in Settings."
                : $"Choose a model for {provider} in Settings.");

        return provider switch
        {
            Providers.Anthropic => new AnthropicClient(key, ps.Model.Trim()),
            Providers.Azure => string.IsNullOrWhiteSpace(ps.Endpoint)
                ? throw new InvalidOperationException("Enter the Azure OpenAI endpoint (https://<resource>.openai.azure.com) in Settings.")
                : new OpenAiClient(provider, key, ps.Model.Trim(), ps.Endpoint.Trim(),
                    string.IsNullOrWhiteSpace(ps.ApiVersion) ? "2024-10-21" : ps.ApiVersion.Trim(), azure: true),
            _ => new OpenAiClient(provider, key, ps.Model.Trim(), ps.Endpoint.Trim(), "", azure: false)
        };
    }

    public static async Task<string> TestAsync(string provider, ProviderSettings ps, CancellationToken ct)
    {
        var client = Create(provider, ps);
        var r = await client.CompleteAsync("You are a connectivity test.",
            new[] { new ChatMessage { Role = ChatRole.User, Text = "Reply with the single word OK." } },
            Array.Empty<ToolDef>(), ct);
        return $"Connected to {provider} using model '{client.Model}'. Reply: {Truncate(r.Text.Trim(), 80)}";
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

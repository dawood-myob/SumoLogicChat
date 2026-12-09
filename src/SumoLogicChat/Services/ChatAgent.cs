using System.Globalization;
using System.Text.Json.Nodes;
using SumoLogicChat.Models;
using SumoLogicChat.Services.Llm;
using SumoLogicChat.Services.Sumo;

namespace SumoLogicChat.Services;

/// <summary>Runs one user turn: calls the LLM, executes Sumo Logic tool calls, and loops until the model answers.</summary>
public sealed class ChatAgent
{
    private readonly AppSettings _settings;

    public bool SettingsDirty { get; private set; }

    public ChatAgent(AppSettings settings) => _settings = settings;

    private static readonly ToolDef SumoSearchTool = new(
        "sumo_search",
        "Run a Sumo Logic search over a time range and return the matching log messages (or aggregate records when the query " +
        "contains aggregation operators such as count/sum/timeslice). Each returned message has a citation id like S2-5 " +
        "that you must use when referencing it. Use keyword searches first, then refine (add _sourceCategory filters, " +
        "'| count by _sourceCategory', '| timeslice 1h | count by _timeslice') to understand large result sets.",
        (JsonObject)JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "Sumo Logic search query. Quote literal strings and GUIDs, e.g. \"0d16dea0-e17c-4caa-a623-e099ab51c943\". Example: _sourceCategory=prod/app \"error\" | count by _sourceHost" },
            "from": { "type": "string", "description": "Start time: relative like -30d, -6h, -15m, or ISO-8601 UTC like 2026-11-01T00:00:00Z. Default -24h." },
            "to": { "type": "string", "description": "End time: 'now' or ISO-8601 UTC. Default now." },
            "max_results": { "type": "integer", "description": "Max messages/records to return (1-500). Keep small (20-100) unless you really need more." },
            "order": { "type": "string", "enum": ["oldest_first", "newest_first"], "description": "Order of returned messages. Use oldest_first to reconstruct a timeline (default)." }
          },
          "required": ["query"]
        }
        """)!);

    public static IReadOnlyList<ToolDef> Tools { get; } = new[] { SumoSearchTool };

    public async Task RunAsync(ChatSession session, string userText, Action onChanged, Action<string> status, CancellationToken ct)
    {
        session.Messages.Add(new ChatMessage { Role = ChatRole.User, Text = userText });
        if (!session.TitleLocked && session.Messages.Count(m => m.Role == ChatRole.User) == 1)
            session.Title = MakeTitle(userText);
        Touch(session, onChanged);

        try
        {
            var provider = _settings.ActiveProvider;
            var ps = _settings.GetProvider(provider);
            var llm = LlmFactory.Create(provider, ps);

            for (var step = 0; step < _settings.MaxToolSteps; step++)
            {
                status(step == 0
                    ? $"Asking {llm.ProviderName} ({llm.Model}) to plan the investigation…"
                    : $"{llm.ProviderName} ({llm.Model}) is analysing the search results…");
                var resp = await llm.CompleteAsync(BuildSystemPrompt(), PrepareHistory(session), Tools, ct);

                var assistant = new ChatMessage
                {
                    Role = ChatRole.Assistant,
                    Text = resp.Text ?? "",
                    Model = $"{llm.ProviderName}: {llm.Model}"
                };
                assistant.ToolCalls.AddRange(resp.ToolCalls);
                session.Messages.Add(assistant);
                Touch(session, onChanged);

                if (resp.ToolCalls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(assistant.Text))
                    {
                        assistant.Text = "(The model returned an empty reply.)";
                        assistant.IsError = true;
                        Touch(session, onChanged);
                    }
                    return;
                }

                foreach (var call in resp.ToolCalls)
                {
                    ct.ThrowIfCancellationRequested();
                    var toolMsg = await ExecuteToolAsync(session, call, status, ct);
                    session.Messages.Add(toolMsg);
                    Touch(session, onChanged);
                }
            }

            session.Messages.Add(new ChatMessage
            {
                Role = ChatRole.Assistant,
                Text = $"I stopped after {_settings.MaxToolSteps} search steps. Tell me to continue, or narrow the question, and I'll pick up from here.",
            });
        }
        catch (OperationCanceledException)
        {
            session.Messages.Add(new ChatMessage { Role = ChatRole.Assistant, Text = "⏹ Stopped.", IsError = true });
        }
        catch (Exception ex)
        {
            session.Messages.Add(new ChatMessage { Role = ChatRole.Assistant, Text = ex.Message, IsError = true });
        }
        finally
        {
            Touch(session, onChanged);
        }
    }

    private static void Touch(ChatSession session, Action onChanged)
    {
        session.Updated = DateTimeOffset.Now;
        try { SessionStore.Save(session); } catch { /* keep chatting even if disk is unavailable */ }
        onChanged();
    }

    private static string MakeTitle(string text)
    {
        var t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= 45 ? t : t[..45].TrimEnd() + "…";
    }

    private string BuildSystemPrompt()
    {
        var now = DateTimeOffset.UtcNow;
        var local = DateTimeOffset.Now;
        return $"""
        You are a log-analysis assistant embedded in a desktop app. You investigate questions by searching the user's Sumo Logic
        account with the sumo_search tool, reading the returned log lines, and explaining what they mean.

        Current time: {now:yyyy-MM-dd HH:mm:ss} UTC (user's local time: {local:yyyy-MM-dd HH:mm:ss} {TimeZoneInfo.Local.StandardName}, UTC{local:zzz}).
        All times you send to and read from Sumo Logic are UTC; mention the UTC time in answers and convert to local when helpful.

        How to work:
        - When the user gives an identifier (GUID, request id, order number, user id…), search for it as a quoted keyword over the requested range
          (e.g. query "0d16dea0-..." with from -30d). If nothing is found, try a wildcard/partial form or a wider window before giving up.
        - Read the actual messages. Identify the services/source categories involved, the sequence of events (timeline), errors/warnings and their
          likely cause, and the final outcome. Follow related ids you discover (correlation/trace/session ids) with further searches when it helps.
        - If a search reports more messages than were returned, say so, and use aggregation queries (count by _sourceCategory, timeslice, count by error text)
          or narrower windows instead of guessing about what you did not see.
        - If a query fails with a syntax error, fix it and retry. Never invent log content, counts, or times - only state what the tool returned.
        - Keep answers concise and structured: short summary first, then timeline/findings, then suggested next steps.

        Citations (important): every message returned by the tool has a ref such as S2-5, and each search itself is S2.
        Cite evidence inline in square brackets, one ref per bracket, e.g. "the payment failed at 03:12:44Z [S1-4] [S1-5]" or refer to a whole search as [S2].
        The app turns these into clickable links that open the exact search in Sumo Logic. Only cite refs that the tool actually returned.
        """;
    }

    /// <summary>Trims old tool output, and repairs history so every tool call has a result (e.g. after Stop).</summary>
    private static List<ChatMessage> PrepareHistory(ChatSession session)
    {
        var src = session.Messages;
        var lastUser = src.FindLastIndex(m => m.Role == ChatRole.User);
        var result = new List<ChatMessage>();

        for (var i = 0; i < src.Count; i++)
        {
            var m = src[i];
            if (m.Role == ChatRole.Tool) continue; // re-added right after the owning assistant message

            if (m.Role == ChatRole.Assistant && m.IsError && m.ToolCalls.Count == 0) continue; // UI-only notices

            result.Add(m);
            if (m.Role != ChatRole.Assistant || m.ToolCalls.Count == 0) continue;

            foreach (var call in m.ToolCalls)
            {
                var existing = src.Skip(i + 1).FirstOrDefault(t => t.Role == ChatRole.Tool && t.ToolCallId == call.Id);
                if (existing == null)
                {
                    result.Add(new ChatMessage { Role = ChatRole.Tool, ToolCallId = call.Id, ToolName = call.Name, Text = "Cancelled before it ran.", IsError = true });
                    continue;
                }
                if (i < lastUser && existing.Text.Length > 1500)
                {
                    existing = new ChatMessage
                    {
                        Role = ChatRole.Tool, ToolCallId = existing.ToolCallId, ToolName = existing.ToolName, IsError = existing.IsError,
                        Text = existing.Text[..1500] + "\n…[older result trimmed to save context; re-run the search if needed]"
                    };
                }
                result.Add(existing);
            }
        }
        return result;
    }

    private async Task<ChatMessage> ExecuteToolAsync(ChatSession session, ToolCall call, Action<string> status, CancellationToken ct)
    {
        var msg = new ChatMessage { Role = ChatRole.Tool, ToolCallId = call.Id, ToolName = call.Name };
        var searchNo = session.Messages.Count(m => m.Activity != null) + 1;
        var activity = new ToolActivity { SearchNumber = searchNo };
        msg.Activity = activity;
        var started = DateTime.UtcNow;

        try
        {
            if (call.Name != "sumo_search") throw new InvalidOperationException($"Unknown tool '{call.Name}'.");

            JsonNode? args;
            try { args = JsonNode.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson); }
            catch { throw new InvalidOperationException("Tool arguments were not valid JSON."); }

            var query = args?["query"]?.ToString();
            if (string.IsNullOrWhiteSpace(query)) throw new InvalidOperationException("'query' is required.");
            activity.Query = query;

            var now = DateTimeOffset.UtcNow;
            var fromText = args?["from"]?.ToString();
            var toText = args?["to"]?.ToString();
            if (!TimeSpec.TryParse(string.IsNullOrWhiteSpace(fromText) ? "-24h" : fromText, now, out var from))
                throw new InvalidOperationException($"Could not parse 'from' value '{fromText}'.");
            if (!TimeSpec.TryParse(string.IsNullOrWhiteSpace(toText) ? "now" : toText, now, out var to))
                throw new InvalidOperationException($"Could not parse 'to' value '{toText}'.");
            if (to <= from) throw new InvalidOperationException("'to' must be later than 'from'.");
            activity.From = from.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
            activity.To = to.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

            var max = args?["max_results"] is JsonValue v && v.TryGetValue<int>(out var mr) ? mr : _settings.MaxMessagesPerSearch;
            max = Math.Clamp(max, 1, Math.Min(500, Math.Max(1, _settings.MaxMessagesPerSearch * 5)));
            var oldestFirst = !string.Equals(args?["order"]?.ToString(), "newest_first", StringComparison.OrdinalIgnoreCase);

            var id = SecretResolver.Get(_settings.SumoAccessIdVar)
                ?? throw new InvalidOperationException($"Environment variable '{_settings.SumoAccessIdVar}' (Sumo Access ID) is not set.");
            var key = SecretResolver.Get(_settings.SumoAccessKeyVar)
                ?? throw new InvalidOperationException($"Environment variable '{_settings.SumoAccessKeyVar}' (Sumo Access Key) is not set.");

            status($"Running search S{searchNo} on Sumo Logic ({activity.From} → {activity.To}): {Shorten(query, 80)}");
            using var sumo = new SumoClient(_settings.SumoApiBase, id, key);
            var r = await sumo.SearchAsync(query, from, to, max, oldestFirst, _settings.SearchTimeoutSeconds, status, ct);
            status($"Search S{searchNo} finished: {(r.RecordCount > 0 ? r.RecordCount : r.MessageCount):N0} {(r.RecordCount > 0 ? "records" : "messages")} found, {r.Messages.Count + r.Records.Count:N0} downloaded in {(DateTime.UtcNow - started).TotalSeconds:0.0}s");

            if (sumo.BaseUrl != SumoClient.NormalizeBase(_settings.SumoApiBase))
            {
                _settings.SumoApiBase = sumo.BaseUrl; // learned the correct regional endpoint
                SettingsDirty = true;
            }

            activity.Status = r.State;
            activity.MessageCount = r.MessageCount;
            activity.RecordCount = r.RecordCount;
            activity.Partial = r.Partial;
            activity.Link = SumoLinks.Search(sumo.BaseUrl, query, from, to);

            var output = BuildResult(r, activity, query, from, to, sumo.BaseUrl);
            msg.Text = output.ToJsonString();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            activity.Error = ex.Message;
            msg.IsError = true;
            msg.Text = new JsonObject { ["error"] = ex.Message }.ToJsonString();
        }
        activity.DurationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        return msg;
    }

    private JsonObject BuildResult(SumoSearchResult r, ToolActivity act, string query, DateTimeOffset from, DateTimeOffset to, string apiBase)
    {
        var prefix = $"S{act.SearchNumber}";
        var root = new JsonObject
        {
            ["search_ref"] = prefix,
            ["query"] = query,
            ["from_utc"] = from.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["to_utc"] = to.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["job_state"] = r.State,
            ["total_messages_matched"] = r.MessageCount,
            ["total_aggregate_records"] = r.RecordCount
        };
        if (r.Partial) root["note"] = "Search timed out before finishing; counts and results are partial.";
        if (r.Warnings.Count > 0) root["warnings"] = new JsonArray(r.Warnings.Select(w => (JsonNode)w).ToArray());

        var budget = _settings.MaxToolResultChars;
        var used = 0;
        var maxChars = Math.Max(100, _settings.MaxCharsPerMessage);

        if (r.Records.Count > 0)
        {
            var rows = new JsonArray();
            foreach (var rec in r.Records)
            {
                var o = new JsonObject();
                foreach (var kv in rec) o[kv.Key] = Clip(kv.Value, 300);
                var len = o.ToJsonString().Length;
                if (used + len > budget) { act.Truncated = true; break; }
                used += len;
                rows.Add(o);
            }
            act.Returned = rows.Count;
            act.Truncated |= rows.Count < r.RecordCount;
            root["records"] = rows;
        }
        else
        {
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "_raw", "_messagetime", "_messageid", "_sourcecategory", "_sourcehost", "_sourcename", "_blockid", "_size",
                "_receipttime", "_format", "_view", "_collectorid", "_sourceid", "_messagecount", "_collector", "_source", "_count"
            };
            var items = new JsonArray();
            var n = 0;
            foreach (var m in r.Messages)
            {
                n++;
                var refId = $"{prefix}-{n}";
                var time = "";
                if (long.TryParse(m.GetValueOrDefault("_messagetime"), out var ms))
                    time = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

                var item = new JsonObject
                {
                    ["ref"] = refId,
                    ["time_utc"] = time,
                    ["source_category"] = m.GetValueOrDefault("_sourcecategory") ?? "",
                    ["source_host"] = m.GetValueOrDefault("_sourcehost") ?? "",
                    ["source_name"] = m.GetValueOrDefault("_sourcename") ?? "",
                    ["message_id"] = m.GetValueOrDefault("_messageid") ?? "",
                    ["raw"] = Clip(m.GetValueOrDefault("_raw") ?? "", maxChars)
                };
                var extra = new JsonObject();
                foreach (var kv in m)
                    if (!skip.Contains(kv.Key) && !string.IsNullOrEmpty(kv.Value)) extra[kv.Key] = Clip(kv.Value, 300);
                if (extra.Count > 0) item["fields"] = extra;

                var len = item.ToJsonString().Length;
                if (used + len > budget) { act.Truncated = true; break; }
                used += len;
                items.Add(item);

                var link = apiBase;
                var url = ms > 0
                    ? SumoLinks.Search(apiBase, act.Query, DateTimeOffset.FromUnixTimeMilliseconds(ms).AddMinutes(-1), DateTimeOffset.FromUnixTimeMilliseconds(ms).AddMinutes(1))
                    : act.Link ?? link;
                act.References.Add(new SearchReference
                {
                    Ref = refId,
                    Url = url,
                    Time = time,
                    MessageId = m.GetValueOrDefault("_messageid") ?? "",
                    Source = m.GetValueOrDefault("_sourcecategory") ?? "",
                    Snippet = Clip(m.GetValueOrDefault("_raw") ?? "", 240)
                });
            }
            act.Returned = items.Count;
            act.Truncated |= items.Count < r.MessageCount;
            root["messages"] = items;
        }

        root["returned"] = act.Returned;
        root["truncated"] = act.Truncated;
        if (act.Truncated)
            root["truncation_note"] = "Not all matches are shown. State this to the user; use aggregations or narrower time windows to cover the rest.";
        return root;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + $"…[+{s.Length - max} chars]";
    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

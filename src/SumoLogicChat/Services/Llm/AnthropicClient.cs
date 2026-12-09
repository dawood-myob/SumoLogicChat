using System.Text.Json.Nodes;
using SumoLogicChat.Models;

namespace SumoLogicChat.Services.Llm;

/// <summary>Anthropic Messages API client with tool use.</summary>
public sealed class AnthropicClient : ILlmClient
{
    private const string Version = "2023-06-01";
    private readonly string _key;

    public string ProviderName => Providers.Anthropic;
    public string Model { get; }

    public AnthropicClient(string key, string model)
    {
        _key = key;
        Model = model;
    }

    private HttpRequestMessage Create(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add("x-api-key", _key);
        req.Headers.Add("anthropic-version", Version);
        return req;
    }

    public async Task<LlmResponse> CompleteAsync(string system, IReadOnlyList<ChatMessage> history,
        IReadOnlyList<ToolDef> tools, CancellationToken ct)
    {
        var messages = new JsonArray();
        JsonArray? pendingResults = null;

        void FlushResults()
        {
            if (pendingResults == null) return;
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
            pendingResults = null;
        }

        foreach (var m in history)
        {
            if (m.Role == ChatRole.Tool)
            {
                pendingResults ??= new JsonArray();
                pendingResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = m.ToolCallId,
                    ["content"] = string.IsNullOrEmpty(m.Text) ? "(empty)" : m.Text,
                    ["is_error"] = m.IsError
                });
                continue;
            }

            FlushResults();
            if (m.Role == ChatRole.User)
            {
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text });
            }
            else
            {
                var blocks = new JsonArray();
                if (!string.IsNullOrWhiteSpace(m.Text))
                    blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
                foreach (var c in m.ToolCalls)
                {
                    JsonNode? input;
                    try { input = JsonNode.Parse(string.IsNullOrWhiteSpace(c.ArgumentsJson) ? "{}" : c.ArgumentsJson); }
                    catch { input = new JsonObject(); }
                    blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = input ?? new JsonObject() });
                }
                if (blocks.Count > 0) messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = blocks });
            }
        }
        FlushResults();

        var body = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = 8192,
            ["system"] = system,
            ["messages"] = messages
        };
        if (tools.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var t in tools)
                arr.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.Schema.DeepClone() });
            body["tools"] = arr;
        }

        var json = await Http.SendJsonAsync(() =>
        {
            var req = Create(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            req.Content = Http.JsonBody(body);
            return req;
        }, ct);

        var result = new LlmResponse();
        if (json["content"] is JsonArray content)
        {
            foreach (var block in content)
            {
                var type = block?["type"]?.ToString();
                if (type == "text") result.Text += block?["text"]?.ToString();
                else if (type == "tool_use")
                    result.ToolCalls.Add(new ToolCall
                    {
                        Id = block?["id"]?.ToString() ?? Guid.NewGuid().ToString("N"),
                        Name = block?["name"]?.ToString() ?? "",
                        ArgumentsJson = block?["input"]?.ToJsonString() ?? "{}"
                    });
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var json = await Http.SendJsonAsync(() => Create(HttpMethod.Get, "https://api.anthropic.com/v1/models?limit=100"), ct);
        return (json["data"] as JsonArray ?? new JsonArray())
            .Select(d => d?["id"]?.ToString() ?? "")
            .Where(id => id.Length > 0)
            .ToList();
    }
}

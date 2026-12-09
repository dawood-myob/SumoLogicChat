using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using SumoLogicChat.Models;

namespace SumoLogicChat.Services.Llm;

/// <summary>OpenAI Chat Completions client; also serves Azure OpenAI (key via api-key header, deployment in URL).</summary>
public sealed class OpenAiClient : ILlmClient
{
    private readonly string _key;
    private readonly string _baseOrEndpoint;
    private readonly string _apiVersion;
    private readonly bool _azure;

    public string ProviderName { get; }
    public string Model { get; }

    public OpenAiClient(string providerName, string key, string model, string endpoint, string apiVersion, bool azure)
    {
        ProviderName = providerName;
        _key = key;
        Model = model;
        _azure = azure;
        _apiVersion = apiVersion;
        _baseOrEndpoint = string.IsNullOrWhiteSpace(endpoint) ? "https://api.openai.com/v1" : endpoint.TrimEnd('/');
    }

    private string ChatUrl => _azure
        ? $"{_baseOrEndpoint}/openai/deployments/{Uri.EscapeDataString(Model)}/chat/completions?api-version={Uri.EscapeDataString(_apiVersion)}"
        : $"{_baseOrEndpoint}/chat/completions";

    private HttpRequestMessage Create(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        if (_azure) req.Headers.Add("api-key", _key);
        else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        return req;
    }

    public async Task<LlmResponse> CompleteAsync(string system, IReadOnlyList<ChatMessage> history,
        IReadOnlyList<ToolDef> tools, CancellationToken ct)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var m in history)
        {
            switch (m.Role)
            {
                case ChatRole.User:
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text });
                    break;
                case ChatRole.Assistant:
                    var a = new JsonObject { ["role"] = "assistant" };
                    a["content"] = string.IsNullOrEmpty(m.Text) ? null : m.Text;
                    if (m.ToolCalls.Count > 0)
                    {
                        var calls = new JsonArray();
                        foreach (var c in m.ToolCalls)
                            calls.Add(new JsonObject
                            {
                                ["id"] = c.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.ArgumentsJson }
                            });
                        a["tool_calls"] = calls;
                    }
                    messages.Add(a);
                    break;
                case ChatRole.Tool:
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Text });
                    break;
            }
        }

        var body = new JsonObject { ["messages"] = messages };
        if (!_azure) body["model"] = Model;
        if (tools.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var t in tools)
                arr.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = t.Schema.DeepClone()
                    }
                });
            body["tools"] = arr;
        }

        var json = await Http.SendJsonAsync(() =>
        {
            var req = Create(HttpMethod.Post, ChatUrl);
            req.Content = Http.JsonBody(body);
            return req;
        }, ct);

        var msg = json["choices"]?[0]?["message"] ?? throw new LlmException("The AI provider returned no choices.");
        var result = new LlmResponse { Text = msg["content"]?.ToString() ?? "" };
        if (msg["tool_calls"] is JsonArray tcs)
            foreach (var tc in tcs)
                result.ToolCalls.Add(new ToolCall
                {
                    Id = tc?["id"]?.ToString() ?? Guid.NewGuid().ToString("N"),
                    Name = tc?["function"]?["name"]?.ToString() ?? "",
                    ArgumentsJson = tc?["function"]?["arguments"]?.ToString() ?? "{}"
                });
        return result;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        if (_azure) return Array.Empty<string>();
        var json = await Http.SendJsonAsync(() => Create(HttpMethod.Get, _baseOrEndpoint + "/models"), ct);
        string[] skip = { "embedding", "whisper", "tts", "dall-e", "moderation", "audio", "realtime", "image", "transcribe", "davinci", "babbage" };
        return (json["data"] as JsonArray ?? new JsonArray())
            .Select(d => d?["id"]?.ToString() ?? "")
            .Where(id => id.Length > 0 && !skip.Any(s => id.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

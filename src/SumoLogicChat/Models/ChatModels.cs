namespace SumoLogicChat.Models;

public enum ChatRole { User, Assistant, Tool }

public sealed class ToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ArgumentsJson { get; set; } = "{}";
}

/// <summary>A citable log line (or search) that the assistant can reference as [S1-3].</summary>
public sealed class SearchReference
{
    public string Ref { get; set; } = "";
    public string Url { get; set; } = "";
    public string Time { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string Source { get; set; } = "";
    public string Snippet { get; set; } = "";
}

/// <summary>What a tool call did - used for the activity cards in the chat view.</summary>
public sealed class ToolActivity
{
    public int SearchNumber { get; set; }
    public string Query { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Status { get; set; } = "";
    public long MessageCount { get; set; }
    public long RecordCount { get; set; }
    public int Returned { get; set; }
    public bool Truncated { get; set; }
    public bool Partial { get; set; }
    public string? Link { get; set; }
    public string? Error { get; set; }
    public long DurationMs { get; set; }
    public List<SearchReference> References { get; set; } = new();
}

public sealed class ChatMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ChatRole Role { get; set; }
    public string Text { get; set; } = "";
    public List<ToolCall> ToolCalls { get; set; } = new();
    public string? ToolCallId { get; set; }
    public string? ToolName { get; set; }
    public bool IsError { get; set; }
    public ToolActivity? Activity { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string? Model { get; set; }
}

public sealed class ChatSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "New chat";
    public bool TitleLocked { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    public List<ChatMessage> Messages { get; set; } = new();
}

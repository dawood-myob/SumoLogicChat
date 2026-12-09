using SumoLogicChat.Services;

namespace SumoLogicChat.Models;

public static class Providers
{
    public const string OpenAI = "OpenAI (ChatGPT)";
    public const string Anthropic = "Anthropic (Claude)";
    public const string Azure = "Azure OpenAI (Microsoft)";

    public static readonly string[] All = { OpenAI, Anthropic, Azure };
}

public sealed class ProviderSettings
{
    /// <summary>Name of the Windows environment variable that holds the API key (never the key itself).</summary>
    public string KeyVar { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Azure: resource endpoint. OpenAI: optional base URL override.</summary>
    public string Endpoint { get; set; } = "";
    public string ApiVersion { get; set; } = "";
}

public sealed class AppSettings
{
    public string ActiveProvider { get; set; } = Providers.OpenAI;

    public string SumoAccessIdVar { get; set; } = "Sumo_Logic_Access_ID";
    public string SumoAccessKeyVar { get; set; } = "Sumo_Logic_Access_Key";
    public string SumoApiBase { get; set; } = "https://api.au.sumologic.com";

    public Dictionary<string, ProviderSettings> ProviderConfigs { get; set; } = new();

    public int MaxMessagesPerSearch { get; set; } = 100;
    public int MaxCharsPerMessage { get; set; } = 1200;
    public int MaxToolResultChars { get; set; } = 60000;
    public int SearchTimeoutSeconds { get; set; } = 180;
    public int MaxToolSteps { get; set; } = 10;

    public ProviderSettings GetProvider(string name)
    {
        if (!ProviderConfigs.TryGetValue(name, out var ps))
        {
            ps = DefaultProvider(name);
            ProviderConfigs[name] = ps;
        }
        return ps;
    }

    public static ProviderSettings DefaultProvider(string name) => name switch
    {
        Providers.OpenAI => new ProviderSettings
        {
            // The first variable that actually exists wins, so a custom name such as OEPN_AI_API_KEY is picked up automatically.
            KeyVar = Pick("OPENAI_API_KEY", "OEPN_AI_API_KEY", "OPEN_AI_API_KEY", "OPENAI_API_KEY"),
            Model = "gpt-4.1"
        },
        Providers.Anthropic => new ProviderSettings { KeyVar = "ANTHROPIC_API_KEY", Model = "claude-sonnet-5-5" },
        _ => new ProviderSettings { KeyVar = "AZURE_OPENAI_API_KEY", Model = "", Endpoint = "", ApiVersion = "2024-10-21" }
    };

    public static AppSettings CreateDefault()
    {
        var s = new AppSettings
        {
            SumoAccessIdVar = Pick("Sumo_Logic_Access_ID", "Sumo_Logic_Access_ID", "SUMO_ACCESS_ID", "SUMOLOGIC_ACCESSID"),
            SumoAccessKeyVar = Pick("Sumo_Logic_Access_Key", "Sumo_Logic_Access_Key", "SUMO_ACCESS_KEY", "SUMOLOGIC_ACCESSKEY")
        };
        s.Normalize();
        return s;
    }

    public void Normalize()
    {
        foreach (var p in Providers.All) GetProvider(p);
        if (!Providers.All.Contains(ActiveProvider)) ActiveProvider = Providers.OpenAI;
    }

    public AppSettings Clone() => System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
        System.Text.Json.JsonSerializer.Serialize(this))!;

    private static string Pick(string fallback, params string[] candidates)
        => candidates.FirstOrDefault(c => SecretResolver.Get(c) != null) ?? fallback;
}

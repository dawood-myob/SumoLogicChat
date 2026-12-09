using System.Text.Json;
using SumoLogicChat.Models;

namespace SumoLogicChat.Services;

public static class AppPaths
{
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SumoLogicChat");
    public static readonly string Sessions = Path.Combine(Root, "sessions");
    public static readonly string Settings = Path.Combine(Root, "settings.json");
    public static readonly string WebView = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SumoLogicChat", "WebView2");
}

public static class ErrorLog
{
    public static void Write(string where, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.AppendAllText(Path.Combine(AppPaths.Root, "error.log"), $"[{DateTime.Now:u}] {where}\r\n{ex}\r\n\r\n");
        }
        catch { }
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
}

public static class SettingsStore
{
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings));
                if (s != null) { s.Normalize(); return s; }
            }
        }
        catch { /* fall back to defaults */ }
        return AppSettings.CreateDefault();
    }

    public static void Save(AppSettings s)
    {
        Directory.CreateDirectory(AppPaths.Root);
        AtomicWrite(AppPaths.Settings, JsonSerializer.Serialize(s, Json.Pretty));
    }

    internal static void AtomicWrite(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}

public static class SessionStore
{
    public static List<ChatSession> LoadAll()
    {
        var list = new List<ChatSession>();
        if (!Directory.Exists(AppPaths.Sessions)) return list;
        foreach (var f in Directory.EnumerateFiles(AppPaths.Sessions, "*.json"))
        {
            try
            {
                var s = JsonSerializer.Deserialize<ChatSession>(File.ReadAllText(f));
                if (s != null) list.Add(s);
            }
            catch { /* skip corrupt file */ }
        }
        return list.OrderByDescending(s => s.Updated).ToList();
    }

    public static void Save(ChatSession s)
    {
        Directory.CreateDirectory(AppPaths.Sessions);
        SettingsStore.AtomicWrite(PathFor(s), JsonSerializer.Serialize(s, Json.Pretty));
    }

    public static void Delete(ChatSession s)
    {
        try { File.Delete(PathFor(s)); } catch { }
    }

    private static string PathFor(ChatSession s) => Path.Combine(AppPaths.Sessions, s.Id + ".json");
}

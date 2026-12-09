namespace SumoLogicChat.Services;

/// <summary>Resolves secrets from Windows environment variables (process, then user, then machine scope).</summary>
public static class SecretResolver
{
    public static string? Get(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            try
            {
                var v = Environment.GetEnvironmentVariable(name, target);
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            catch { /* scope not accessible */ }
        }
        return null;
    }

    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Length <= 8) return new string('•', value.Length);
        return $"{value[..3]}…{value[^2..]} ({value.Length} chars)";
    }

    public static string Describe(string? varName)
    {
        if (string.IsNullOrWhiteSpace(varName)) return "✘ enter a variable name";
        var v = Get(varName);
        return v == null ? "✘ not found" : "✔ found  " + Mask(v);
    }
}

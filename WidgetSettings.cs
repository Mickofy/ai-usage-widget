using System.Text.Json;

namespace CodexUsageWidget;

internal sealed class WidgetSettings
{
    private static readonly object Sync = new();

    public int? X { get; set; }
    public int? Y { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool ResetAlertsEnabled { get; set; } = true;
    public int ScalePercent { get; set; } = 100;
    public string ActiveProvider { get; set; } = nameof(UsageProvider.Codex);
    public List<string>? EnabledProviders { get; set; }

    public int GetNormalizedScalePercent() => ScalePercent switch
    {
        85 or 100 or 125 or 150 => ScalePercent,
        _ => 100
    };

    public IReadOnlyList<UsageProvider> GetEnabledProviders()
    {
        if (EnabledProviders is null || EnabledProviders.Count == 0)
        {
            return new[]
            {
                UsageProvider.Codex,
                UsageProvider.Antigravity,
                UsageProvider.Claude
            };
        }

        var parsed = new List<UsageProvider>();
        foreach (string name in EnabledProviders)
        {
            if (Enum.TryParse<UsageProvider>(name, ignoreCase: true, out UsageProvider provider) &&
                !parsed.Contains(provider))
            {
                parsed.Add(provider);
            }
        }

        if (parsed.Count == 0)
        {
            return new[]
            {
                UsageProvider.Codex,
                UsageProvider.Antigravity,
                UsageProvider.Claude
            };
        }

        return parsed;
    }

    public UsageProvider GetActiveProvider()
    {
        IReadOnlyList<UsageProvider> enabled = GetEnabledProviders();

        if (Enum.TryParse<UsageProvider>(
                ActiveProvider,
                ignoreCase: true,
                out UsageProvider provider) &&
            enabled.Contains(provider))
        {
            return provider;
        }

        return enabled[0];
    }

    private static string SettingsDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexUsageWidget");

    private static string SettingsPath =>
        Path.Combine(SettingsDirectory, "settings.json");

    public static WidgetSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return new WidgetSettings();

            string json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<WidgetSettings>(json)
                ?? new WidgetSettings();
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not load widget settings", ex);
            return new WidgetSettings();
        }
    }

    public static void Save(WidgetSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            string json = JsonSerializer.Serialize(
                settings,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                });

            lock (Sync)
            {
                File.WriteAllText(SettingsPath, json);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not save widget settings", ex);
        }
    }
}

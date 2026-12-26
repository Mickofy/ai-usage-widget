using System.Net.Http.Headers;
using System.Text.Json;

namespace CodexUsageWidget;

internal sealed class ClaudeUsageService : IDisposable
{
    private const int FiveHourMinutes = 300;
    private const int WeeklyMinutes = 10080;
    private static readonly Uri UsageEndpoint = new("https://api.anthropic.com/api/oauth/usage");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _httpClient;
    private bool _disposed;

    public ClaudeUsageService()
    {
        _httpClient = new HttpClient
        {
            Timeout = RequestTimeout
        };
    }

    public async Task<UsageSnapshot> GetUsageAsync(
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(ClaudeUsageService));

        string token = ReadAccessToken();

        using var request = new HttpRequestMessage(HttpMethod.Get, UsageEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        request.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.1.75");

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string reason = response.ReasonPhrase ?? "HTTP error";
            throw new InvalidOperationException(
                $"Claude usage request failed ({(int)response.StatusCode} {reason}).");
        }

        return ParseUsageJson(body);
    }

    internal static string ReadAccessToken(string? credentialsPathOverride = null)
    {
        string path = credentialsPathOverride ?? GetCredentialsPath();
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                "Claude credentials not found. Sign in with Claude Code (`claude auth login`).");
        }

        string json = File.ReadAllText(path);
        return ParseAccessToken(json);
    }

    internal static string ParseAccessToken(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Claude credentials file is empty.");

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        if (!root.TryGetProperty("claudeAiOauth", out JsonElement oauthNode) ||
            oauthNode.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                "Claude OAuth credentials were not found. Sign in with Claude Code.");
        }

        if (oauthNode.TryGetProperty("expiresAt", out JsonElement expiresNode) &&
            expiresNode.ValueKind == JsonValueKind.Number &&
            expiresNode.TryGetInt64(out long expiresAtMs))
        {
            DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(expiresAtMs);
            if (expiresAt <= DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException(
                    "Claude OAuth token has expired. Run `claude` to refresh your session.");
            }
        }

        if (!oauthNode.TryGetProperty("accessToken", out JsonElement tokenNode) ||
            tokenNode.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Claude OAuth access token is missing.");
        }

        string? token = tokenNode.GetString();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Claude OAuth access token is empty.");

        return token;
    }

    internal static UsageSnapshot ParseUsageJson(
        string json,
        DateTimeOffset? retrievedAt = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Claude usage API returned an empty response.");

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        UsageWindow? fiveHour = ParseWindow(root, "five_hour", FiveHourMinutes);
        UsageWindow? weekly = ParseWindow(root, "seven_day", WeeklyMinutes);

        if (fiveHour is null && weekly is null)
        {
            throw new InvalidOperationException(
                "Claude usage response did not include five_hour or seven_day limits.");
        }

        return new UsageSnapshot(
            fiveHour,
            weekly,
            retrievedAt ?? DateTimeOffset.Now);
    }

    private static UsageWindow? ParseWindow(
        JsonElement root,
        string propertyName,
        int durationMinutes)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement node) ||
            node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!node.TryGetProperty("utilization", out JsonElement utilNode) ||
            utilNode.ValueKind != JsonValueKind.Number ||
            !utilNode.TryGetDouble(out double utilization))
        {
            return null;
        }

        double usedPercent = Math.Clamp(utilization, 0d, 100d);

        DateTimeOffset? resetsAt = null;
        if (node.TryGetProperty("resets_at", out JsonElement resetNode) &&
            resetNode.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(resetNode.GetString(), out DateTimeOffset parsedReset))
        {
            resetsAt = parsedReset;
        }

        return new UsageWindow(durationMinutes, usedPercent, resetsAt);
    }

    private static string GetCredentialsPath()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        string baseDir = !string.IsNullOrWhiteSpace(configDir)
            ? configDir
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".claude");

        return Path.Combine(baseDir, ".credentials.json");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _httpClient.Dispose();
    }
}

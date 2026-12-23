using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace CodexUsageWidget;

internal sealed class AntigravityUsageService
{
    private const int FiveHourMinutes = 300;
    private const int WeeklyMinutes = 10080;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);

    public async Task<UsageSnapshot> GetUsageAsync(
        CancellationToken cancellationToken = default)
    {
        string output = await RunUsageCommandAsync(cancellationToken);
        return ParseUsageJson(output);
    }

    internal static UsageSnapshot ParseUsageJson(
        string json,
        DateTimeOffset? retrievedAt = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(
                "Antigravity CLI returned an empty usage response.");
        }

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        if (root.TryGetProperty("status", out JsonElement statusNode) &&
            statusNode.ValueKind == JsonValueKind.String)
        {
            string? status = statusNode.GetString();
            if (!string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                string detail = ExtractErrorDetail(root) ?? status ?? "Unknown error";
                throw new InvalidOperationException(
                    $"Antigravity usage command failed: {detail}");
            }
        }

        if (!root.TryGetProperty("command", out JsonElement commandNode) ||
            commandNode.ValueKind != JsonValueKind.Object ||
            !commandNode.TryGetProperty("data", out JsonElement dataNode) ||
            dataNode.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                "Antigravity usage output did not include quota data.");
        }

        if (!dataNode.TryGetProperty("groups", out JsonElement groupsNode) ||
            groupsNode.ValueKind != JsonValueKind.Array)
        {
            string? summary = root.TryGetProperty("response", out JsonElement responseNode) &&
                              responseNode.ValueKind == JsonValueKind.String
                ? responseNode.GetString()
                : null;

            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(summary)
                    ? "No 5h/weekly quota buckets available for this Antigravity account."
                    : summary.Trim());
        }

        var groups = new List<UsageGroupSnapshot>();

        foreach (JsonElement groupElement in groupsNode.EnumerateArray())
        {
            if (groupElement.ValueKind != JsonValueKind.Object)
                continue;

            string groupName =
                groupElement.TryGetProperty("name", out JsonElement nameNode) &&
                nameNode.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nameNode.GetString())
                    ? nameNode.GetString()!.Trim()
                    : "Antigravity";

            UsageWindow? fiveHour = null;
            UsageWindow? weekly = null;

            if (groupElement.TryGetProperty("buckets", out JsonElement bucketsNode) &&
                bucketsNode.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement bucket in bucketsNode.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object)
                        continue;

                    if (!bucket.TryGetProperty(
                            "remaining_fraction",
                            out JsonElement remainingNode) ||
                        remainingNode.ValueKind != JsonValueKind.Number ||
                        !remainingNode.TryGetDouble(out double remainingFraction))
                    {
                        continue;
                    }

                    DateTimeOffset? resetAt = ParseResetTime(bucket);
                    int? durationMinutes = ResolveWindowDuration(bucket);

                    if (durationMinutes == FiveHourMinutes)
                    {
                        UsageWindow candidate = UsageWindow.FromRemainingFraction(
                            FiveHourMinutes,
                            remainingFraction,
                            resetAt);

                        if (fiveHour is null || candidate.UsedPercent > fiveHour.UsedPercent)
                            fiveHour = candidate;
                    }
                    else if (durationMinutes == WeeklyMinutes)
                    {
                        UsageWindow candidate = UsageWindow.FromRemainingFraction(
                            WeeklyMinutes,
                            remainingFraction,
                            resetAt);

                        if (weekly is null || candidate.UsedPercent > weekly.UsedPercent)
                            weekly = candidate;
                    }
                }
            }

            if (fiveHour is not null || weekly is not null)
                groups.Add(new UsageGroupSnapshot(groupName, fiveHour, weekly));
        }

        if (groups.Count == 0)
        {
            throw new InvalidOperationException(
                "No 5h or weekly quota buckets found in Antigravity usage output.");
        }

        UsageGroupSnapshot primary =
            groups.FirstOrDefault(
                g => g.Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
            ?? groups[0];

        List<UsageGroupSnapshot> extraGroups = groups
            .Where(g => !ReferenceEquals(g, primary))
            .ToList();

        return new UsageSnapshot(
            primary.FiveHour,
            primary.Weekly,
            retrievedAt ?? DateTimeOffset.Now,
            extraGroups.Count > 0 ? extraGroups : null,
            primary.Name);
    }

    private static async Task<string> RunUsageCommandAsync(
        CancellationToken cancellationToken)
    {
        ProcessStartInfo psi = BuildStartInfo();

        using var process = new Process { StartInfo = psi };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException(
                    "Failed to start Antigravity CLI (`agy`).");
            }
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Could not start Antigravity CLI. Confirm `agy usage` works in PowerShell.",
                ex);
        }

        using var timeoutCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException(
                "Timed out waiting for `agy usage --json`.");
        }
        catch
        {
            TryKill(process);
            throw;
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (!string.IsNullOrWhiteSpace(stderr))
            AppLog.Write("[agy stderr] " + stderr.Trim());

        if (process.ExitCode != 0)
        {
            string detail = !string.IsNullOrWhiteSpace(stderr)
                ? stderr.Trim()
                : !string.IsNullOrWhiteSpace(stdout)
                    ? stdout.Trim()
                    : $"Exit code {process.ExitCode}";

            throw new InvalidOperationException(
                $"Antigravity CLI failed: {detail}");
        }

        return stdout;
    }

    private static ProcessStartInfo BuildStartInfo()
    {
        string? agyExecutable = ResolveAgyExecutable();

        if (!string.IsNullOrWhiteSpace(agyExecutable))
        {
            var directPsi = new ProcessStartInfo
            {
                FileName = agyExecutable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            directPsi.ArgumentList.Add("usage");
            directPsi.ArgumentList.Add("--json");
            return directPsi;
        }

        var fallbackPsi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/d /s /c \"agy usage --json\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        return fallbackPsi;
    }

    private static string? ResolveAgyExecutable()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string entry in pathEnv.Split(
                         Path.PathSeparator,
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string candidate = Path.Combine(entry, "agy.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        string defaultInstall = Path.Combine(localAppData, "agy", "bin", "agy.exe");
        return File.Exists(defaultInstall) ? defaultInstall : null;
    }

    private static int? ResolveWindowDuration(JsonElement bucket)
    {
        if (bucket.TryGetProperty("window", out JsonElement windowNode) &&
            windowNode.ValueKind == JsonValueKind.String)
        {
            string? window = windowNode.GetString();
            if (string.Equals(window, "5h", StringComparison.OrdinalIgnoreCase))
                return FiveHourMinutes;
            if (string.Equals(window, "weekly", StringComparison.OrdinalIgnoreCase))
                return WeeklyMinutes;
        }

        if (bucket.TryGetProperty("id", out JsonElement idNode) &&
            idNode.ValueKind == JsonValueKind.String)
        {
            string? id = idNode.GetString();
            if (id is not null)
            {
                if (id.EndsWith("-5h", StringComparison.OrdinalIgnoreCase))
                    return FiveHourMinutes;
                if (id.EndsWith("-weekly", StringComparison.OrdinalIgnoreCase))
                    return WeeklyMinutes;
            }
        }

        return null;
    }

    private static DateTimeOffset? ParseResetTime(JsonElement bucket)
    {
        if (!bucket.TryGetProperty("reset_time", out JsonElement resetNode) ||
            resetNode.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? raw = resetNode.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsed))
        {
            return parsed.ToLocalTime();
        }

        return null;
    }

    private static string? ExtractErrorDetail(JsonElement root)
    {
        if (root.TryGetProperty("error", out JsonElement errorNode))
        {
            if (errorNode.ValueKind == JsonValueKind.String)
                return errorNode.GetString();
            if (errorNode.ValueKind == JsonValueKind.Object &&
                errorNode.TryGetProperty("message", out JsonElement msgNode) &&
                msgNode.ValueKind == JsonValueKind.String)
            {
                return msgNode.GetString();
            }
        }

        if (root.TryGetProperty("response", out JsonElement responseNode) &&
            responseNode.ValueKind == JsonValueKind.String)
        {
            return responseNode.GetString();
        }

        return null;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(1000);
            }
        }
        catch
        {
        }
    }
}

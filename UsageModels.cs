namespace CodexUsageWidget;

internal enum UsageProvider
{
    Codex,
    Antigravity,
    Claude
}

internal sealed record UsageWindow(
    int WindowDurationMinutes,
    double UsedPercent,
    DateTimeOffset? ResetsAt)
{
    public double RemainingPercent =>
        Math.Clamp(100d - UsedPercent, 0d, 100d);

    public static UsageWindow FromRemainingFraction(
        int windowDurationMinutes,
        double remainingFraction,
        DateTimeOffset? resetsAt)
    {
        double remainingPercent = Math.Round(
            Math.Clamp(remainingFraction, 0d, 1d) * 100d,
            MidpointRounding.AwayFromZero);
        double usedPercent = Math.Clamp(100d - remainingPercent, 0d, 100d);
        return new UsageWindow(windowDurationMinutes, usedPercent, resetsAt);
    }
}

internal sealed record UsageGroupSnapshot(
    string Name,
    UsageWindow? FiveHour,
    UsageWindow? Weekly);

internal sealed record UsageSnapshot(
    UsageWindow? FiveHour,
    UsageWindow? Weekly,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<UsageGroupSnapshot>? ExtraGroups = null,
    string? PrimaryGroupName = null);

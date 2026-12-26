namespace CodexUsageWidget;

internal enum UsageWindowKind
{
    FiveHour,
    Weekly
}

internal readonly record struct ResetAlertEvent(
    UsageProvider Provider,
    bool FiveHourReset,
    bool WeeklyReset)
{
    public bool HasAny => FiveHourReset || WeeklyReset;
}

internal sealed class ResetAlertDetector
{
    private const double FullThresholdPercent = 99.95d;

    private readonly Dictionary<(UsageProvider Provider, UsageWindowKind Kind), double> _lastRemaining = new();

    public ResetAlertEvent Observe(UsageProvider provider, UsageSnapshot snapshot)
    {
        bool fiveHourReset = ObserveWindow(provider, UsageWindowKind.FiveHour, snapshot.FiveHour);
        bool weeklyReset = ObserveWindow(provider, UsageWindowKind.Weekly, snapshot.Weekly);
        return new ResetAlertEvent(provider, fiveHourReset, weeklyReset);
    }

    private bool ObserveWindow(
        UsageProvider provider,
        UsageWindowKind kind,
        UsageWindow? window)
    {
        if (window is null)
            return false;

        var key = (provider, kind);
        double current = window.RemainingPercent;
        bool hasPrevious = _lastRemaining.TryGetValue(key, out double previous);
        _lastRemaining[key] = current;

        if (!hasPrevious)
            return false;

        return !IsFull(previous) && IsFull(current);
    }

    public static bool IsFull(double remainingPercent) =>
        remainingPercent >= FullThresholdPercent;
}

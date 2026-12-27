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
    private const double ArmThresholdPercent = 95.0d;
    private static readonly TimeSpan AlertCooldown = TimeSpan.FromMinutes(30);

    private readonly Dictionary<(UsageProvider Provider, UsageWindowKind Kind), WindowAlertState> _states = new();

    public ResetAlertEvent Observe(
        UsageProvider provider,
        UsageSnapshot snapshot,
        DateTimeOffset? nowOverride = null)
    {
        DateTimeOffset now = nowOverride ?? snapshot.RetrievedAt;
        bool fiveHourReset = ObserveWindow(provider, UsageWindowKind.FiveHour, snapshot.FiveHour, now);
        bool weeklyReset = ObserveWindow(provider, UsageWindowKind.Weekly, snapshot.Weekly, now);
        return new ResetAlertEvent(provider, fiveHourReset, weeklyReset);
    }

    private bool ObserveWindow(
        UsageProvider provider,
        UsageWindowKind kind,
        UsageWindow? window,
        DateTimeOffset now)
    {
        if (window is null)
            return false;

        var key = (provider, kind);
        double current = window.RemainingPercent;

        if (!_states.TryGetValue(key, out WindowAlertState? state))
        {
            state = new WindowAlertState
            {
                Armed = current <= ArmThresholdPercent
            };
            _states[key] = state;
            return false;
        }

        if (current <= ArmThresholdPercent)
        {
            state.Armed = true;
            return false;
        }

        if (!IsFull(current))
            return false;

        if (!state.Armed)
            return false;

        bool inCooldown = state.LastAlertedAt is DateTimeOffset lastAlert &&
                          (now - lastAlert) < AlertCooldown;
        bool resetTimeAdvanced = window.ResetsAt is DateTimeOffset newReset &&
                                 state.LastAlertedResetAt is DateTimeOffset oldReset &&
                                 (newReset - oldReset) > TimeSpan.FromMinutes(5);

        if (inCooldown && !resetTimeAdvanced)
            return false;

        state.Armed = false;
        state.LastAlertedAt = now;
        state.LastAlertedResetAt = window.ResetsAt;
        return true;
    }

    public static bool IsFull(double remainingPercent) =>
        remainingPercent >= FullThresholdPercent;

    private sealed class WindowAlertState
    {
        public bool Armed { get; set; }
        public DateTimeOffset? LastAlertedAt { get; set; }
        public DateTimeOffset? LastAlertedResetAt { get; set; }
    }
}

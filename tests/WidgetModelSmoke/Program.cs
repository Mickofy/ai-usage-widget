using CodexUsageWidget;

static void Expect(double actual, double expected, string label)
{
    if (Math.Abs(actual - expected) > 0.0001)
        throw new Exception($"{label}: expected {expected}, got {actual}");
}

static void ExpectTrue(bool condition, string label)
{
    if (!condition)
        throw new Exception($"Assertion failed: {label}");
}

Expect(new UsageWindow(300, 0, null).RemainingPercent, 100, "No usage");
Expect(new UsageWindow(300, 25.5, null).RemainingPercent, 74.5, "Partial usage");
Expect(new UsageWindow(300, 100, null).RemainingPercent, 0, "At limit");
Expect(new UsageWindow(300, 140, null).RemainingPercent, 0, "Out-of-range percentage");
Expect(new UsageWindow(300, -3, null).RemainingPercent, 100, "Negative usage");

Expect(UsageWindow.FromRemainingFraction(300, 0.9398, null).RemainingPercent, 94, "Fraction 0.9398");
Expect(UsageWindow.FromRemainingFraction(10080, 0.96995, null).RemainingPercent, 97, "Fraction 0.96995");
Expect(UsageWindow.FromRemainingFraction(300, 1.5, null).RemainingPercent, 100, "Clamped upper fraction");
Expect(UsageWindow.FromRemainingFraction(300, -0.2, null).RemainingPercent, 0, "Clamped lower fraction");

var snapshot = new UsageSnapshot(new UsageWindow(300, 22, null), null, DateTimeOffset.UtcNow);
if (snapshot.FiveHour?.WindowDurationMinutes != 300 || snapshot.Weekly is not null)
    throw new Exception("UsageSnapshot values were not retained");

const string sampleAgyJson = """
{
  "status": "SUCCESS",
  "command": {
    "name": "usage",
    "data": {
      "groups": [
        {
          "name": "Gemini Models",
          "buckets": [
            {
              "id": "gemini-weekly",
              "window": "weekly",
              "remaining_fraction": 0.9699500203132629,
              "reset_time": "2026-12-30T10:20:19Z"
            },
            {
              "id": "gemini-5h",
              "window": "5h",
              "remaining_fraction": 0.9398000240325928,
              "reset_time": "2026-12-23T18:36:26Z"
            }
          ]
        },
        {
          "name": "Claude and GPT models",
          "buckets": [
            {
              "id": "3p-weekly",
              "window": "weekly",
              "remaining_fraction": 1
            },
            {
              "id": "3p-5h",
              "window": "5h",
              "remaining_fraction": 1
            }
          ]
        }
      ]
    }
  }
}
""";

UsageSnapshot agySnapshot = AntigravityUsageService.ParseUsageJson(sampleAgyJson);
Expect(agySnapshot.FiveHour?.RemainingPercent ?? -1, 94, "AGY Gemini 5h");
Expect(agySnapshot.Weekly?.RemainingPercent ?? -1, 97, "AGY Gemini Weekly");
ExpectTrue(agySnapshot.FiveHour?.ResetsAt is not null, "AGY 5h reset parsed");
ExpectTrue(agySnapshot.Weekly?.ResetsAt is not null, "AGY weekly reset parsed");
ExpectTrue(agySnapshot.PrimaryGroupName == "Gemini Models", "AGY primary group name");
ExpectTrue(agySnapshot.ExtraGroups?.Count == 1, "AGY extra group count");
ExpectTrue(agySnapshot.ExtraGroups?[0].Name == "Claude and GPT models", "AGY extra group name");
Expect(agySnapshot.ExtraGroups?[0].FiveHour?.RemainingPercent ?? -1, 100, "AGY 3p 5h");
Expect(agySnapshot.ExtraGroups?[0].Weekly?.RemainingPercent ?? -1, 100, "AGY 3p weekly");

bool threwOnErrorStatus = false;
try
{
    AntigravityUsageService.ParseUsageJson("""{"status":"ERROR","response":"Not signed in"}""");
}
catch (InvalidOperationException ex)
{
    threwOnErrorStatus = ex.Message.Contains("Not signed in", StringComparison.Ordinal);
}
ExpectTrue(threwOnErrorStatus, "AGY error status throws descriptive error");

ExpectTrue(new WidgetSettings().GetActiveProvider() == UsageProvider.Codex, "Default provider is Codex");
ExpectTrue(new WidgetSettings { ActiveProvider = "Antigravity" }.GetActiveProvider() == UsageProvider.Antigravity, "Antigravity provider parsed");
ExpectTrue(new WidgetSettings { ActiveProvider = "unknown" }.GetActiveProvider() == UsageProvider.Codex, "Invalid provider falls back to Codex");
ExpectTrue(new WidgetSettings().ResetAlertsEnabled, "Reset alerts enabled by default");

var detector = new ResetAlertDetector();
var t0 = DateTimeOffset.UtcNow;
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 0, null), t0), t0).HasAny, "Initial 100% does not alert");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 20, null), new UsageWindow(10080, 5, null), t0), t0).HasAny, "Dropping below 100% does not alert");
var fiveHourAlert = detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 5, null), t0), t0);
ExpectTrue(fiveHourAlert.FiveHourReset && !fiveHourAlert.WeeklyReset, "5h refill to 100% alerts only 5h");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 5, null), t0), t0).HasAny, "Staying at 100% does not repeat alert");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 2, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(5)).HasAny, "Small 98% dip does not re-arm");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(7)).HasAny, "Jitter 98%->100% does not repeat alert");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 10, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(10)).HasAny, "Drop to 90% arms");
ExpectTrue(!detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(12)).HasAny, "Cooldown suppresses repeat alert within 30m");
ExpectTrue(detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 10, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(35)).HasAny == false, "Re-arm after 35m");
ExpectTrue(detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 5, null), t0), t0.AddMinutes(37)).FiveHourReset, "Alert fires again after cooldown");
var weeklyAlert = detector.Observe(UsageProvider.Codex, new UsageSnapshot(new UsageWindow(300, 0, null), new UsageWindow(10080, 0, null), t0), t0.AddMinutes(37));
ExpectTrue(!weeklyAlert.FiveHourReset && weeklyAlert.WeeklyReset, "Weekly refill to 100% alerts only Weekly");

const string sampleClaudeUsageJson = """
{
  "five_hour": {
    "utilization": 37.0,
    "resets_at": "2026-12-27T08:00:00+00:00"
  },
  "seven_day": {
    "utilization": 26.5,
    "resets_at": "2026-12-30T14:59:59+00:00"
  }
}
""";
UsageSnapshot claudeSnapshot = ClaudeUsageService.ParseUsageJson(sampleClaudeUsageJson);
Expect(claudeSnapshot.FiveHour?.RemainingPercent ?? -1, 63, "Claude 5h remaining");
Expect(claudeSnapshot.Weekly?.RemainingPercent ?? -1, 73.5, "Claude weekly remaining");
ExpectTrue(claudeSnapshot.FiveHour?.ResetsAt is not null, "Claude 5h reset parsed");
ExpectTrue(claudeSnapshot.Weekly?.ResetsAt is not null, "Claude weekly reset parsed");

long futureExpMs = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeMilliseconds();
string sampleCreds = "{\"claudeAiOauth\":{\"accessToken\":\"sk-ant-oat01-test\",\"expiresAt\":" + futureExpMs + "}}";
ExpectTrue(ClaudeUsageService.ParseAccessToken(sampleCreds) == "sk-ant-oat01-test", "Claude OAuth token parsed");

var defaultSettings = new WidgetSettings();
ExpectTrue(defaultSettings.GetEnabledProviders().Count == 3, "All 3 providers enabled by default");
var filteredSettings = new WidgetSettings
{
    ActiveProvider = "Claude",
    EnabledProviders = new List<string> { "Codex", "Antigravity" }
};
ExpectTrue(filteredSettings.GetEnabledProviders().Count == 2, "Filtered enabled providers count");
ExpectTrue(filteredSettings.GetActiveProvider() == UsageProvider.Codex, "Active provider falls back to first enabled");
ExpectTrue(new WidgetSettings().GetNormalizedScalePercent() == 100, "Default scale is 100%");
ExpectTrue(new WidgetSettings { ScalePercent = 125 }.GetNormalizedScalePercent() == 125, "Supported scale 125% preserved");
ExpectTrue(new WidgetSettings { ScalePercent = 999 }.GetNormalizedScalePercent() == 100, "Unsupported scale falls back to 100%");

Console.WriteLine("Widget model smoke tests passed (offline; no credentials used).");

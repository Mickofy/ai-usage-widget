using Microsoft.Win32;

namespace CodexUsageWidget;

internal sealed class WidgetApplicationContext : ApplicationContext
{
    private readonly FloatingWidgetForm _widget;
    private readonly CodexUsageService _codexService = new();
    private readonly AntigravityUsageService _antigravityService = new();
    private readonly ClaudeUsageService _claudeService = new();
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _countdownTimer;
    private readonly System.Windows.Forms.Timer _zOrderTimer;
    private readonly HashSet<UsageProvider> _refreshingProviders = new();
    private readonly ResetAlertDetector _resetAlertDetector = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _traySwitchItem;
    private readonly Dictionary<UsageProvider, ToolStripMenuItem> _trayProviderItems = new();
    private readonly Dictionary<int, ToolStripMenuItem> _traySizeItems = new();
    private readonly ToolStripMenuItem _trayAlwaysOnTopItem;
    private readonly ToolStripMenuItem _trayResetAlertsItem;
    private readonly Icon? _trayIconResource;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showEventRegistration;

    private bool _syncingAlwaysOnTop;
    private bool _syncingResetAlerts;
    private bool _syncingEnabledProviders;
    private bool _exiting;

    public WidgetApplicationContext()
    {
        _widget = new FloatingWidgetForm();
        _widget.RefreshRequested += async (_, _) => await RefreshAllAsync();
        _widget.ProviderChanged += async (_, provider) =>
        {
            UpdateTrayState();
            if (_widget.NeedsRefresh(provider))
                await RefreshProviderAsync(provider);
        };
        _widget.EnabledProvidersChanged += async (_, enabled) =>
        {
            SyncTrayEnabledProviders(enabled);
            UpdateTrayState();
            foreach (UsageProvider provider in enabled)
            {
                if (_widget.NeedsRefresh(provider))
                    await RefreshProviderAsync(provider);
            }
        };
        _widget.AlwaysOnTopChanged += (_, enabled) => SyncTrayAlwaysOnTop(enabled);
        _widget.ResetAlertsChanged += (_, enabled) => SyncTrayResetAlerts(enabled);
        _widget.ScalePercentChanged += (_, scalePercent) => SyncTrayScale(scalePercent);
        _widget.TestAlertRequested += (_, _) =>
            ShowResetAlert(new ResetAlertEvent(_widget.ActiveProvider, true, true));
        _widget.ExitRequested += (_, _) => ExitApp();
        _widget.OpenLogRequested += (_, _) => OpenLog();

        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("Show widget", null, (_, _) => _widget.RevealWidget());
        _traySwitchItem = new ToolStripMenuItem("Switch to AGY");
        _traySwitchItem.Click += (_, _) => _widget.ToggleProvider();
        _trayMenu.Items.Add(_traySwitchItem);

        var trayVisibleAgentsMenu = new ToolStripMenuItem("Visible agents");
        foreach (UsageProvider provider in Enum.GetValues<UsageProvider>())
        {
            string label = provider switch
            {
                UsageProvider.Antigravity => "AGY",
                UsageProvider.Claude => "Claude",
                _ => "Codex"
            };
            var item = new ToolStripMenuItem(label)
            {
                Checked = _widget.IsProviderEnabled(provider),
                CheckOnClick = true
            };
            item.CheckedChanged += (_, _) =>
            {
                if (!_syncingEnabledProviders)
                    _widget.SetProviderEnabled(provider, item.Checked);
            };
            _trayProviderItems[provider] = item;
            trayVisibleAgentsMenu.DropDownItems.Add(item);
        }
        _trayMenu.Items.Add(trayVisibleAgentsMenu);

        var traySizeMenu = new ToolStripMenuItem("Size");
        foreach ((int percent, string label) in new[]
        {
            (85, "Compact (85%)"),
            (100, "Small (100%)"),
            (125, "Medium (125%)"),
            (150, "Large (150%)")
        })
        {
            var item = new ToolStripMenuItem(label)
            {
                Checked = percent == _widget.ScalePercent
            };
            item.Click += (_, _) => _widget.SetScalePercent(percent);
            _traySizeItems[percent] = item;
            traySizeMenu.DropDownItems.Add(item);
        }
        _trayMenu.Items.Add(traySizeMenu);
        _trayMenu.Items.Add("Refresh", null, async (_, _) => await RefreshAllAsync());

        _trayAlwaysOnTopItem = new ToolStripMenuItem("Always on top")
        {
            Checked = _widget.IsAlwaysOnTop,
            CheckOnClick = true
        };
        _trayAlwaysOnTopItem.CheckedChanged += (_, _) =>
        {
            if (!_syncingAlwaysOnTop)
                _widget.SetAlwaysOnTop(_trayAlwaysOnTopItem.Checked);
        };
        _trayMenu.Items.Add(_trayAlwaysOnTopItem);

        _trayResetAlertsItem = new ToolStripMenuItem("Reset alerts (100%)")
        {
            Checked = _widget.AreResetAlertsEnabled,
            CheckOnClick = true
        };
        _trayResetAlertsItem.CheckedChanged += (_, _) =>
        {
            if (!_syncingResetAlerts)
                _widget.SetResetAlertsEnabled(_trayResetAlertsItem.Checked);
        };
        _trayMenu.Items.Add(_trayResetAlertsItem);

        _trayMenu.Items.Add(
            "Test alert",
            null,
            (_, _) => ShowResetAlert(new ResetAlertEvent(_widget.ActiveProvider, true, true)));

        _trayMenu.Items.Add("Reset position", null, (_, _) =>
        {
            _widget.ResetPosition();
            _widget.RevealWidget();
        });
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Open log", null, (_, _) => OpenLog());
        _trayMenu.Items.Add("Exit", null, (_, _) => ExitApp());

        _trayIconResource = _widget.CreateTrayIcon();
        _trayIcon = new NotifyIcon
        {
            Icon = _trayIconResource ?? SystemIcons.Application,
            Text = "Codex / AGY Usage Widget",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _widget.RevealWidget();
        };

        _showEvent = new EventWaitHandle(
            initialState: false,
            mode: EventResetMode.AutoReset,
            name: Program.ShowEventName);
        _showEventRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            (_, _) => BeginInvokeOnWidget(() => _widget.RevealWidget()),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _refreshTimer = new System.Windows.Forms.Timer
        {
            Interval = 2 * 60 * 1000
        };
        _refreshTimer.Tick += async (_, _) => await RefreshAllAsync();
        _refreshTimer.Start();

        _countdownTimer = new System.Windows.Forms.Timer
        {
            Interval = 30 * 1000
        };
        _countdownTimer.Tick += (_, _) => _widget.UpdateCountdowns();
        _countdownTimer.Start();

        _zOrderTimer = new System.Windows.Forms.Timer
        {
            Interval = 3 * 1000
        };
        _zOrderTimer.Tick += (_, _) => _widget.EnsureOnTop();
        _zOrderTimer.Start();

        _widget.Show();
        SyncTrayAlwaysOnTop(_widget.IsAlwaysOnTop);
        SyncTrayResetAlerts(_widget.AreResetAlertsEnabled);
        SyncTrayEnabledProviders(_widget.EnabledProviders);
        SyncTrayScale(_widget.ScalePercent);
        UpdateTrayState();
        _ = RefreshAllAsync();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        BeginInvokeOnWidget(() =>
        {
            _widget.EnsureOnScreen();
            _widget.EnsureOnTop();
        });
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or
            SessionSwitchReason.RemoteConnect or
            SessionSwitchReason.ConsoleConnect)
        {
            BeginInvokeOnWidget(() =>
            {
                _widget.EnsureOnScreen();
                _widget.EnsureOnTop();
            });
        }
    }

    private void BeginInvokeOnWidget(Action action)
    {
        if (_exiting || _widget.IsDisposed || !_widget.IsHandleCreated)
            return;

        try
        {
            _widget.BeginInvoke(() =>
            {
                if (!_exiting && !_widget.IsDisposed)
                    action();
            });
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void SyncTrayAlwaysOnTop(bool enabled)
    {
        _syncingAlwaysOnTop = true;
        _trayAlwaysOnTopItem.Checked = enabled;
        _syncingAlwaysOnTop = false;
    }

    private void SyncTrayResetAlerts(bool enabled)
    {
        _syncingResetAlerts = true;
        _trayResetAlertsItem.Checked = enabled;
        _syncingResetAlerts = false;
    }

    private void SyncTrayEnabledProviders(IReadOnlyList<UsageProvider> enabled)
    {
        _syncingEnabledProviders = true;
        foreach (var (provider, item) in _trayProviderItems)
            item.Checked = enabled.Contains(provider);
        _syncingEnabledProviders = false;
    }

    private void SyncTrayScale(int scalePercent)
    {
        foreach (var (percent, item) in _traySizeItems)
            item.Checked = percent == scalePercent;
    }

    private void ShowResetAlert(ResetAlertEvent alert)
    {
        if (_exiting || !alert.HasAny)
            return;

        string providerName = alert.Provider switch
        {
            UsageProvider.Antigravity => "AGY",
            UsageProvider.Claude => "Claude",
            _ => "Codex"
        };

        string body = (alert.FiveHourReset, alert.WeeklyReset) switch
        {
            (true, true) => "5h Usage and Weekly are back at 100%.",
            (true, false) => "5h Usage is back at 100%.",
            _ => "Weekly is back at 100%."
        };

        _widget.TriggerResetEffect(
            alert.Provider,
            alert.FiveHourReset,
            alert.WeeklyReset);

        ResetAlertSound.Play();

        try
        {
            _trayIcon.ShowBalloonTip(
                5000,
                $"{providerName} quota reset to 100%",
                body,
                ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not display reset notification balloon", ex);
        }
    }

    private void UpdateTrayState()
    {
        IReadOnlyList<UsageProvider> enabled = _widget.EnabledProviders;
        UsageProvider active = _widget.ActiveProvider;

        if (enabled.Count <= 1)
        {
            _traySwitchItem.Text = "Switch agent (only 1 visible)";
            _traySwitchItem.Enabled = false;
        }
        else
        {
            int index = -1;
            for (int i = 0; i < enabled.Count; i++)
            {
                if (enabled[i] == active)
                {
                    index = i;
                    break;
                }
            }
            UsageProvider next = enabled[index < 0 ? 0 : (index + 1) % enabled.Count];
            string nextLabel = next switch
            {
                UsageProvider.Antigravity => "AGY",
                UsageProvider.Claude => "Claude",
                _ => "Codex"
            };
            _traySwitchItem.Text = $"Switch to {nextLabel}";
            _traySwitchItem.Enabled = true;
        }

        string activeLabel = active switch
        {
            UsageProvider.Antigravity => "AGY",
            UsageProvider.Claude => "Claude",
            _ => "Codex"
        };
        _trayIcon.Text = $"Usage Widget — {activeLabel} (click to show)";
    }

    private Task RefreshAllAsync()
    {
        if (_exiting)
            return Task.CompletedTask;

        var tasks = _widget.EnabledProviders
            .Select(RefreshProviderAsync)
            .ToArray();

        return Task.WhenAll(tasks);
    }

    private async Task RefreshProviderAsync(UsageProvider provider)
    {
        if (_exiting || !_refreshingProviders.Add(provider))
            return;

        _widget.SetLoading(provider);

        try
        {
            UsageSnapshot snapshot = provider switch
            {
                UsageProvider.Codex => await _codexService.GetUsageAsync(),
                UsageProvider.Antigravity => await _antigravityService.GetUsageAsync(),
                UsageProvider.Claude => await _claudeService.GetUsageAsync(),
                _ => throw new InvalidOperationException($"Unsupported provider: {provider}")
            };

            if (!_exiting)
            {
                _widget.SetSnapshot(provider, snapshot);

                ResetAlertEvent alert = _resetAlertDetector.Observe(provider, snapshot);
                if (alert.HasAny && _widget.AreResetAlertsEnabled)
                    ShowResetAlert(alert);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"{provider} widget refresh failed", ex);
            if (!_exiting)
                _widget.SetError(provider, ex.Message);
        }
        finally
        {
            _refreshingProviders.Remove(provider);
        }
    }

    private static void OpenLog()
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);

            if (!File.Exists(AppLog.LogPath))
            {
                File.WriteAllText(
                    AppLog.LogPath,
                    "No log entries yet." + Environment.NewLine);
            }

            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo
                {
                    FileName = AppLog.LogPath,
                    UseShellExecute = true
                });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Could not open log",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void ExitApp()
    {
        if (_exiting)
            return;

        _exiting = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;

        _showEventRegistration.Unregister(null);
        _showEvent.Dispose();

        _refreshTimer.Stop();
        _countdownTimer.Stop();
        _zOrderTimer.Stop();

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _trayMenu.Dispose();
        _trayIconResource?.Dispose();

        _codexService.Dispose();
        _claudeService.Dispose();

        _refreshTimer.Dispose();
        _countdownTimer.Dispose();
        _zOrderTimer.Dispose();

        _widget.AllowClose();
        _widget.Close();
        _widget.Dispose();

        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_exiting)
            ExitApp();

        base.Dispose(disposing);
    }
}

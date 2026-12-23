using Microsoft.Win32;

namespace CodexUsageWidget;

internal sealed class WidgetApplicationContext : ApplicationContext
{
    private readonly FloatingWidgetForm _widget;
    private readonly CodexUsageService _codexService = new();
    private readonly AntigravityUsageService _antigravityService = new();
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _countdownTimer;
    private readonly System.Windows.Forms.Timer _zOrderTimer;
    private readonly HashSet<UsageProvider> _refreshingProviders = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _traySwitchItem;
    private readonly ToolStripMenuItem _trayAlwaysOnTopItem;
    private readonly Icon? _trayIconResource;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showEventRegistration;

    private bool _syncingAlwaysOnTop;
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
        _widget.AlwaysOnTopChanged += (_, enabled) => SyncTrayAlwaysOnTop(enabled);
        _widget.ExitRequested += (_, _) => ExitApp();
        _widget.OpenLogRequested += (_, _) => OpenLog();

        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("Show widget", null, (_, _) => _widget.RevealWidget());
        _traySwitchItem = new ToolStripMenuItem("Switch to AGY");
        _traySwitchItem.Click += (_, _) => _widget.ToggleProvider();
        _trayMenu.Items.Add(_traySwitchItem);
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

    private void UpdateTrayState()
    {
        bool isCodex = _widget.ActiveProvider == UsageProvider.Codex;
        _traySwitchItem.Text = isCodex ? "Switch to AGY" : "Switch to Codex";
        _trayIcon.Text = isCodex
            ? "Usage Widget — Codex (click to show)"
            : "Usage Widget — AGY (click to show)";
    }

    private Task RefreshAllAsync()
    {
        if (_exiting)
            return Task.CompletedTask;

        return Task.WhenAll(
            RefreshProviderAsync(UsageProvider.Codex),
            RefreshProviderAsync(UsageProvider.Antigravity));
    }

    private async Task RefreshProviderAsync(UsageProvider provider)
    {
        if (_exiting || !_refreshingProviders.Add(provider))
            return;

        _widget.SetLoading(provider);

        try
        {
            UsageSnapshot snapshot = provider == UsageProvider.Codex
                ? await _codexService.GetUsageAsync()
                : await _antigravityService.GetUsageAsync();

            if (!_exiting)
                _widget.SetSnapshot(provider, snapshot);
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

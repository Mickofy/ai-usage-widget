using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CodexUsageWidget;

internal sealed class FloatingWidgetForm : Form
{
    private const int BaseWidgetWidth = 162;
    private const int BaseWidgetHeight = 56;
    private const int ScreenMargin = 18;
    private const int DragThresholdPx = 5;
    private const float BaseCornerRadius = 12f;
    private const byte CardBackgroundAlpha = 230;
    private const int AlertAnimIntervalMs = 50;
    private const int AlertPulseCycleTicks = 48; // ~2.4s smooth monochrome breathing cycle

    private static readonly Color CardBackground = Color.FromArgb(18, 22, 28);
    private static readonly Color CardHoverBackground = Color.FromArgb(28, 34, 43);
    private static readonly Color CardHoverBorder = Color.FromArgb(90, 255, 255, 255);
    private static readonly Color CardPressBorder = Color.FromArgb(140, 255, 255, 255);
    private static readonly Color LabelColor = Color.FromArgb(170, 173, 180);
    private static readonly Color ValueColor = Color.FromArgb(246, 246, 247);
    private static readonly Color AlertGlowColor = Color.FromArgb(246, 248, 252);
    private static readonly Color AlertLabelColor = Color.FromArgb(222, 226, 232);
    private static readonly Color AlertValueColor = Color.FromArgb(255, 255, 255);
    private static readonly Color DepletedIconColor = Color.FromArgb(242, 74, 74);

    private readonly ToolTip _toolTip = new();
    private readonly ToolStripMenuItem _switchProviderItem;
    private readonly ToolStripMenuItem _alwaysOnTopItem;
    private readonly ToolStripMenuItem _resetAlertsItem;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _alertAnimTimer = new()
    {
        Interval = AlertAnimIntervalMs
    };
    private Font _labelFont = null!;
    private Font _valueFont = null!;

    private readonly Dictionary<UsageProvider, ProviderViewState> _providerStates = new()
    {
        [UsageProvider.Codex] = new ProviderViewState(),
        [UsageProvider.Antigravity] = new ProviderViewState(),
        [UsageProvider.Claude] = new ProviderViewState()
    };
    private readonly List<UsageProvider> _enabledProviders = new()
    {
        UsageProvider.Codex,
        UsageProvider.Antigravity,
        UsageProvider.Claude
    };
    private readonly Dictionary<UsageProvider, ToolStripMenuItem> _providerMenuItems = new();
    private readonly Dictionary<int, ToolStripMenuItem> _sizeMenuItems = new();

    private OpenAiBlossomRenderer? _codexMarkRenderer;
    private OpenAiBlossomRenderer? _antigravityMarkRenderer;
    private OpenAiBlossomRenderer? _claudeMarkRenderer;
    private UsageProvider _activeProvider = UsageProvider.Codex;
    private bool _allowClose;
    private bool _hovered;
    private bool _mouseDown;
    private bool _didDrag;
    private bool _restoringSettings;
    private bool _resetAlertsEnabled = true;
    private int _scalePercent = 100;
    private int _alertAnimTick;
    private UsageProvider? _alertProvider;
    private bool _alertFiveHour;
    private bool _alertWeekly;
    private Point _dragStartCursor;
    private Point _dragStartLocation;

    public event EventHandler? RefreshRequested;
    public event EventHandler<UsageProvider>? ProviderChanged;
    public event EventHandler<IReadOnlyList<UsageProvider>>? EnabledProvidersChanged;
    public event EventHandler<bool>? AlwaysOnTopChanged;
    public event EventHandler<bool>? ResetAlertsChanged;
    public event EventHandler<int>? ScalePercentChanged;
    public event EventHandler? TestAlertRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? OpenLogRequested;

    public UsageProvider ActiveProvider => _activeProvider;
    public IReadOnlyList<UsageProvider> EnabledProviders => _enabledProviders;
    public bool IsAlwaysOnTop => TopMost;
    public bool AreResetAlertsEnabled => _resetAlertsEnabled;
    public int ScalePercent => _scalePercent;

    private float ScaleFactor => _scalePercent / 100f;
    private int CurrentWidgetWidth => (int)Math.Round(BaseWidgetWidth * ScaleFactor);
    private int CurrentWidgetHeight => (int)Math.Round(BaseWidgetHeight * ScaleFactor);
    private float CurrentCornerRadius => BaseCornerRadius * ScaleFactor;

    public FloatingWidgetForm()
    {
        Text = "Codex / AGY / Claude Usage Widget";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Cursor = Cursors.Hand;
        RebuildFonts();
        ApplyWidgetSize();
        AutoScaleMode = AutoScaleMode.None;

        try
        {
            _codexMarkRenderer = OpenAiBlossomRenderer.Load();
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not load official OpenAI Blossom asset", ex);
        }

        try
        {
            _antigravityMarkRenderer = OpenAiBlossomRenderer.LoadAntigravityMark();
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not load official Antigravity mark asset", ex);
        }

        try
        {
            _claudeMarkRenderer = OpenAiBlossomRenderer.LoadClaudeMark();
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not load Claude mark asset", ex);
        }

        _toolTip.InitialDelay = 300;
        _toolTip.ReshowDelay = 100;
        _toolTip.AutoPopDelay = 12_000;
        _toolTip.ShowAlways = true;
        _toolTip.SetToolTip(this, "Loading Codex usage…");

        _menu = new ContextMenuStrip();
        _switchProviderItem = new ToolStripMenuItem("Switch to AGY");
        _switchProviderItem.Click += (_, _) => ToggleProvider();
        _menu.Items.Add(_switchProviderItem);

        var visibleAgentsMenu = new ToolStripMenuItem("Visible agents");
        foreach (UsageProvider provider in Enum.GetValues<UsageProvider>())
        {
            var item = new ToolStripMenuItem(GetProviderDisplayName(provider))
            {
                Checked = true,
                CheckOnClick = true
            };
            item.CheckedChanged += (_, _) =>
                SetProviderEnabled(provider, item.Checked);
            _providerMenuItems[provider] = item;
            visibleAgentsMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(visibleAgentsMenu);

        var sizeMenu = new ToolStripMenuItem("Size");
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
                Checked = percent == _scalePercent
            };
            item.Click += (_, _) => SetScalePercent(percent);
            _sizeMenuItems[percent] = item;
            sizeMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(sizeMenu);

        _menu.Items.Add(
            "Refresh",
            null,
            (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty));

        _alwaysOnTopItem = new ToolStripMenuItem("Always on top")
        {
            Checked = true,
            CheckOnClick = true
        };
        _alwaysOnTopItem.CheckedChanged += (_, _) =>
            SetAlwaysOnTop(_alwaysOnTopItem.Checked);
        _menu.Items.Add(_alwaysOnTopItem);

        _resetAlertsItem = new ToolStripMenuItem("Reset alerts (100%)")
        {
            Checked = true,
            CheckOnClick = true
        };
        _resetAlertsItem.CheckedChanged += (_, _) =>
            SetResetAlertsEnabled(_resetAlertsItem.Checked);
        _menu.Items.Add(_resetAlertsItem);

        _menu.Items.Add(
            "Test alert",
            null,
            (_, _) => TestAlertRequested?.Invoke(this, EventArgs.Empty));

        _menu.Items.Add("Reset position", null, (_, _) => ResetPosition());

        _alertAnimTimer.Tick += (_, _) =>
        {
            _alertAnimTick = (_alertAnimTick + 1) % AlertPulseCycleTicks;
            RenderLayeredWindow();
        };
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(
            "Open log",
            null,
            (_, _) => OpenLogRequested?.Invoke(this, EventArgs.Empty));
        _menu.Items.Add(
            "Exit",
            null,
            (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));
        ContextMenuStrip = _menu;

        MouseDown += DragMouseDown;
        MouseMove += DragMouseMove;
        MouseUp += DragMouseUp;
        MouseEnter += (_, _) =>
        {
            _hovered = true;
            RefreshHoverText();
            RenderLayeredWindow();
        };
        MouseLeave += (_, _) =>
        {
            _hovered = false;
            RenderLayeredWindow();
        };

        Shown += (_, _) =>
        {
            RestorePosition();
            UpdateProviderMenuText();
            RefreshHoverText();
            RenderLayeredWindow();
        };

        FormClosing += (_, e) =>
        {
            if (_allowClose)
                return;

            e.Cancel = true;
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WsExToolWindow = 0x00000080;
            const int WsExLayered = 0x00080000;

            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExLayered;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        const int DwmwaNcRenderingPolicy = 2;
        const int DwmncrpDisabled = 1;
        int policy = DwmncrpDisabled;

        try
        {
            DwmSetWindowAttribute(
                Handle,
                DwmwaNcRenderingPolicy,
                ref policy,
                sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // Continue without DWM customization.
        }
        catch (EntryPointNotFoundException)
        {
            // Continue without DWM customization.
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // A layered window is rendered entirely through UpdateLayeredWindow.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // A layered window is rendered entirely through UpdateLayeredWindow.
    }

    private Bitmap BuildWidgetBitmap()
    {
        int width = CurrentWidgetWidth;
        int height = CurrentWidgetHeight;
        float cornerRadius = CurrentCornerRadius;
        float s = ScaleFactor;

        var bitmap = new Bitmap(
            width,
            height,
            PixelFormat.Format32bppPArgb);

        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        Color baseCardColor = _hovered ? CardHoverBackground : CardBackground;
        float pulse = GetAlertPulseIntensity();

        if (pulse > 0f)
        {
            baseCardColor = BlendColor(baseCardColor, AlertGlowColor, pulse * 0.10f);
        }

        using (GraphicsPath cardPath = RoundedRect(
                   new RectangleF(0.5f, 0.5f, width - 1f, height - 1f),
                   cornerRadius))
        using (var cardBrush = new SolidBrush(Color.FromArgb(
                   CardBackgroundAlpha,
                   baseCardColor.R,
                   baseCardColor.G,
                   baseCardColor.B)))
        {
            graphics.FillPath(cardBrush, cardPath);

            if (pulse > 0f)
            {
                using GraphicsPath innerHaloPath = RoundedRect(
                    new RectangleF(1.75f, 1.75f, width - 3.5f, height - 3.5f),
                    Math.Max(1f, cornerRadius - 1.25f));
                int haloAlpha = Math.Clamp((int)Math.Round(18 + pulse * 52), 0, 255);
                using var haloPen = new Pen(
                    Color.FromArgb(haloAlpha, AlertGlowColor),
                    2.5f * s);
                graphics.DrawPath(haloPen, innerHaloPath);

                int rimAlpha = Math.Clamp((int)Math.Round(95 + pulse * 145), 0, 255);
                using var rimPen = new Pen(
                    Color.FromArgb(rimAlpha, AlertGlowColor),
                    1.15f);
                graphics.DrawPath(rimPen, cardPath);
            }
            else if (_hovered)
            {
                Color borderColor = (_mouseDown && !_didDrag)
                    ? CardPressBorder
                    : CardHoverBorder;
                using var borderPen = new Pen(borderColor, 1f);
                graphics.DrawPath(borderPen, cardPath);
            }
        }

        UsageSnapshot? snapshot = GetActiveViewState().Snapshot;
        DrawProviderMark(graphics, snapshot);

        bool highlightActiveProvider = pulse > 0f && _alertProvider == _activeProvider;
        DrawMetricRow(
            graphics,
            "5h Usage",
            FormatPercent(snapshot?.FiveHour),
            9f * s,
            highlightActiveProvider && _alertFiveHour ? pulse : 0f);
        DrawMetricRow(
            graphics,
            "Weekly",
            FormatPercent(snapshot?.Weekly),
            29f * s,
            highlightActiveProvider && _alertWeekly ? pulse : 0f);

        return bitmap;
    }

    private void RenderLayeredWindow()
    {
        if (!IsHandleCreated || IsDisposed)
            return;

        using Bitmap bitmap = BuildWidgetBitmap();

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return;

        IntPtr memoryDc = CreateCompatibleDC(screenDc);
        if (memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memoryDc, hBitmap);

            var destination = new NativePoint(Left, Top);
            var source = new NativePoint(0, 0);
            var size = new NativeSize(bitmap.Width, bitmap.Height);
            var blend = new BlendFunction
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = 1
            };

            if (!UpdateLayeredWindow(
                    Handle,
                    screenDc,
                    ref destination,
                    ref size,
                    memoryDc,
                    ref source,
                    0,
                    ref blend,
                    2))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not render layered widget", ex);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
                SelectObject(memoryDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);

            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        if (TopMost)
            ApplyZOrder(topMost: true, activate: false);
    }

    private void DrawProviderMark(Graphics graphics, UsageSnapshot? snapshot)
    {
        float s = ScaleFactor;
        Color iconColor = IsSnapshotDepleted(snapshot)
            ? DepletedIconColor
            : Color.White;

        if (_activeProvider == UsageProvider.Antigravity)
        {
            _antigravityMarkRenderer?.Draw(
                graphics,
                new RectangleF(13f * s, 16f * s, 24f * s, 24f * s),
                iconColor);
            return;
        }

        if (_activeProvider == UsageProvider.Claude)
        {
            _claudeMarkRenderer?.Draw(
                graphics,
                new RectangleF(13f * s, 16f * s, 24f * s, 24f * s),
                iconColor);
            return;
        }

        _codexMarkRenderer?.Draw(
            graphics,
            new RectangleF(12f * s, 15f * s, 26f * s, 26f * s),
            iconColor);
    }

    private static bool IsSnapshotDepleted(UsageSnapshot? snapshot)
    {
        if (snapshot is null)
            return false;

        return IsWindowDepleted(snapshot.FiveHour) || IsWindowDepleted(snapshot.Weekly);
    }

    private static bool IsWindowDepleted(UsageWindow? window) =>
        window is not null && window.RemainingPercent < 0.05d;

    private void DrawMetricRow(
        Graphics graphics,
        string label,
        string value,
        float y,
        float highlightPulse)
    {
        Color labelColor = highlightPulse > 0f
            ? BlendColor(LabelColor, AlertLabelColor, highlightPulse * 0.7f)
            : LabelColor;
        Color valueColor = highlightPulse > 0f
            ? BlendColor(ValueColor, AlertValueColor, highlightPulse)
            : ValueColor;

        using var labelBrush = new SolidBrush(labelColor);
        using var valueBrush = new SolidBrush(valueColor);

        // Compact layout with comfortable room for "5h Usage" and "100%".
        float s = ScaleFactor;
        RectangleF labelRect = new(45f * s, y, 62f * s, 18f * s);
        RectangleF valueRect = new(107f * s, y - (0.5f * s), 45f * s, 19f * s);

        using var labelFormat = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap
        };

        using var valueFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap
        };

        graphics.DrawString(
            label,
            _labelFont,
            labelBrush,
            labelRect,
            labelFormat);

        graphics.DrawString(
            value,
            _valueFont,
            valueBrush,
            valueRect,
            valueFormat);
    }

    public bool NeedsRefresh(UsageProvider provider)
    {
        ProviderViewState state = _providerStates[provider];
        return state.Snapshot is null || state.State == WidgetState.Error;
    }

    public void SetLoading(UsageProvider provider)
    {
        ProviderViewState state = _providerStates[provider];
        state.State = WidgetState.Loading;
        state.ErrorMessage = null;

        if (provider == _activeProvider)
        {
            RefreshHoverText();
            RenderLayeredWindow();
        }
    }

    public void SetSnapshot(UsageProvider provider, UsageSnapshot snapshot)
    {
        ProviderViewState state = _providerStates[provider];
        state.Snapshot = snapshot;
        state.ErrorMessage = null;
        state.State = WidgetState.Live;

        if (provider == _activeProvider)
        {
            RefreshHoverText();
            RenderLayeredWindow();
        }
    }

    public void SetError(UsageProvider provider, string message)
    {
        ProviderViewState state = _providerStates[provider];
        state.ErrorMessage = message;
        state.State = WidgetState.Error;

        if (provider == _activeProvider)
        {
            RefreshHoverText();
            RenderLayeredWindow();
        }
    }

    public void TriggerResetEffect(
        UsageProvider provider,
        bool fiveHourReset,
        bool weeklyReset)
    {
        if (IsDisposed || (!fiveHourReset && !weeklyReset))
            return;

        _alertProvider = provider;
        _alertFiveHour = fiveHourReset;
        _alertWeekly = weeklyReset;
        _alertAnimTick = 0;

        _alertAnimTimer.Stop();
        _alertAnimTimer.Start();
        RenderLayeredWindow();
    }

    private float GetAlertPulseIntensity()
    {
        if (_alertProvider is null)
            return 0f;

        double phase = (double)_alertAnimTick / AlertPulseCycleTicks;
        double wave = 0.5d - 0.5d * Math.Cos(phase * Math.PI * 2d);
        return (float)(0.22d + 0.78d * wave);
    }

    public void ClearResetEffect()
    {
        if (_alertProvider is null && !_alertAnimTimer.Enabled)
            return;

        _alertAnimTimer.Stop();
        _alertAnimTick = 0;
        _alertProvider = null;
        _alertFiveHour = false;
        _alertWeekly = false;
        RenderLayeredWindow();
    }

    private static Color BlendColor(Color from, Color to, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        int r = (int)Math.Round(from.R + (to.R - from.R) * t);
        int g = (int)Math.Round(from.G + (to.G - from.G) * t);
        int b = (int)Math.Round(from.B + (to.B - from.B) * t);
        return Color.FromArgb(r, g, b);
    }

    public void UpdateCountdowns() => RefreshHoverText();

    public void AllowClose() => _allowClose = true;

    public bool IsProviderEnabled(UsageProvider provider) =>
        _enabledProviders.Contains(provider);

    public void ToggleProvider()
    {
        UsageProvider? next = GetNextEnabledProvider();
        if (next is null)
            return;

        SetActiveProvider(next.Value, save: true, notify: true);
    }

    private UsageProvider? GetNextEnabledProvider()
    {
        if (_enabledProviders.Count <= 1)
            return null;

        int index = _enabledProviders.IndexOf(_activeProvider);
        int nextIndex = index < 0 ? 0 : (index + 1) % _enabledProviders.Count;
        return _enabledProviders[nextIndex];
    }

    public void SetProviderEnabled(UsageProvider provider, bool enabled)
    {
        if (_restoringSettings)
            return;

        if (!enabled && _enabledProviders.Count <= 1 && _enabledProviders.Contains(provider))
        {
            // Keep at least one agent visible on the widget.
            if (_providerMenuItems.TryGetValue(provider, out ToolStripMenuItem? item))
            {
                _restoringSettings = true;
                item.Checked = true;
                _restoringSettings = false;
            }
            return;
        }

        bool changed = false;
        if (enabled && !_enabledProviders.Contains(provider))
        {
            _enabledProviders.Clear();
            foreach (UsageProvider p in Enum.GetValues<UsageProvider>())
            {
                if (p == provider || (_providerMenuItems.TryGetValue(p, out var mi) && mi.Checked))
                    _enabledProviders.Add(p);
            }
            changed = true;
        }
        else if (!enabled && _enabledProviders.Contains(provider))
        {
            _enabledProviders.Remove(provider);
            changed = true;
        }

        if (_providerMenuItems.TryGetValue(provider, out ToolStripMenuItem? menuItem) &&
            menuItem.Checked != enabled)
        {
            _restoringSettings = true;
            menuItem.Checked = enabled;
            _restoringSettings = false;
        }

        if (!changed)
            return;

        if (!_enabledProviders.Contains(_activeProvider))
        {
            _activeProvider = _enabledProviders[0];
            ProviderChanged?.Invoke(this, _activeProvider);
        }

        UpdateProviderMenuText();
        RefreshHoverText();
        RenderLayeredWindow();
        SaveCurrentSettings();
        EnabledProvidersChanged?.Invoke(this, _enabledProviders.ToArray());
    }

    private void SetActiveProvider(
        UsageProvider provider,
        bool save,
        bool notify)
    {
        if (_activeProvider == provider)
            return;

        _activeProvider = provider;
        UpdateProviderMenuText();
        RefreshHoverText();
        RenderLayeredWindow();

        if (save && !_restoringSettings)
            SaveCurrentSettings();

        if (notify)
            ProviderChanged?.Invoke(this, provider);
    }

    private void UpdateProviderMenuText()
    {
        UsageProvider? next = GetNextEnabledProvider();
        if (next is null)
        {
            _switchProviderItem.Text = "Switch agent (only 1 visible)";
            _switchProviderItem.Enabled = false;
        }
        else
        {
            _switchProviderItem.Text = $"Switch to {GetProviderDisplayName(next.Value)}";
            _switchProviderItem.Enabled = true;
        }
    }

    public void RestorePosition()
    {
        WidgetSettings settings = WidgetSettings.Load();

        _restoringSettings = true;
        _alwaysOnTopItem.Checked = settings.AlwaysOnTop;
        TopMost = settings.AlwaysOnTop;
        _resetAlertsEnabled = settings.ResetAlertsEnabled;
        _resetAlertsItem.Checked = settings.ResetAlertsEnabled;
        _scalePercent = settings.GetNormalizedScalePercent();
        foreach (var (percent, item) in _sizeMenuItems)
            item.Checked = percent == _scalePercent;
        RebuildFonts();
        ApplyWidgetSize();
        _enabledProviders.Clear();
        _enabledProviders.AddRange(settings.GetEnabledProviders());
        foreach (var (provider, item) in _providerMenuItems)
            item.Checked = _enabledProviders.Contains(provider);
        _activeProvider = settings.GetActiveProvider();
        _restoringSettings = false;

        if (settings.X is int x && settings.Y is int y)
        {
            Rectangle candidate = new(x, y, Width, Height);
            if (Screen.AllScreens.Any(
                    screen => screen.WorkingArea.IntersectsWith(candidate)))
            {
                Location = ClampToVisibleArea(candidate.Location);
                return;
            }
        }

        ResetPosition(save: false);
    }

    public void ResetPosition() => ResetPosition(save: true);

    private void ResetPosition(bool save)
    {
        Screen screen = Screen.FromPoint(Cursor.Position);
        Rectangle area = screen.WorkingArea;

        Location = new Point(
            area.Right - Width - ScreenMargin,
            area.Bottom - Height - ScreenMargin);

        if (save)
            SaveCurrentSettings();
    }

    public void SetAlwaysOnTop(bool enabled)
    {
        if (_alwaysOnTopItem.Checked != enabled)
        {
            _alwaysOnTopItem.Checked = enabled;
            return;
        }

        TopMost = enabled;
        ApplyZOrder(topMost: enabled, activate: false);

        if (!_restoringSettings)
        {
            SaveCurrentSettings();
            AlwaysOnTopChanged?.Invoke(this, enabled);
        }
    }

    public void SetResetAlertsEnabled(bool enabled)
    {
        if (_resetAlertsItem.Checked != enabled)
        {
            _resetAlertsItem.Checked = enabled;
            return;
        }

        _resetAlertsEnabled = enabled;

        if (!_restoringSettings)
        {
            SaveCurrentSettings();
            ResetAlertsChanged?.Invoke(this, enabled);
        }
    }

    public void SetScalePercent(int scalePercent)
    {
        int normalized = scalePercent is 85 or 100 or 125 or 150 ? scalePercent : 100;
        if (_scalePercent == normalized)
            return;

        _scalePercent = normalized;
        foreach (var (percent, item) in _sizeMenuItems)
            item.Checked = percent == normalized;

        RebuildFonts();
        ApplyWidgetSize();
        EnsureOnScreen();

        if (!_restoringSettings)
        {
            SaveCurrentSettings();
            ScalePercentChanged?.Invoke(this, normalized);
        }
    }

    private void RebuildFonts()
    {
        float s = ScaleFactor;
        _labelFont?.Dispose();
        _valueFont?.Dispose();
        _labelFont = new Font("Inter", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        _valueFont = new Font("Inter SemiBold", 14.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void ApplyWidgetSize()
    {
        var size = new Size(CurrentWidgetWidth, CurrentWidgetHeight);
        MinimumSize = size;
        MaximumSize = size;
        ClientSize = size;
    }

    public void EnsureOnTop()
    {
        if (!TopMost || !IsHandleCreated || IsDisposed || _draggingOrDown())
            return;

        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;

        if (!Visible)
            Visible = true;

        ApplyZOrder(topMost: true, activate: false);
    }

    public void EnsureOnScreen()
    {
        if (!IsHandleCreated || IsDisposed)
            return;

        Rectangle widgetRect = new(Location.X, Location.Y, Width, Height);
        bool intersectsAnyScreen = Screen.AllScreens.Any(
            screen => screen.WorkingArea.IntersectsWith(widgetRect));

        if (!intersectsAnyScreen)
            ResetPosition(save: true);
        else
            Location = ClampToVisibleArea(Location);

        RenderLayeredWindow();
    }

    public void RevealWidget()
    {
        if (IsDisposed)
            return;

        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;

        if (!Visible)
            Show();

        EnsureOnScreen();
        ApplyZOrder(topMost: TopMost, activate: true);
    }

    public Icon? CreateTrayIcon()
    {
        try
        {
            using var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.CompositingQuality = CompositingQuality.HighQuality;

                using (GraphicsPath badgePath = RoundedRect(new RectangleF(1f, 1f, 30f, 30f), 7f))
                using (var badgeBrush = new SolidBrush(Color.FromArgb(255, 18, 22, 28)))
                {
                    graphics.FillPath(badgeBrush, badgePath);
                }

                if (_codexMarkRenderer is not null)
                    _codexMarkRenderer.Draw(graphics, new RectangleF(5f, 5f, 22f, 22f));
                else if (_antigravityMarkRenderer is not null)
                    _antigravityMarkRenderer.Draw(graphics, new RectangleF(6f, 6f, 20f, 20f));
            }

            IntPtr hIcon = bitmap.GetHicon();
            try
            {
                using Icon temp = Icon.FromHandle(hIcon);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Could not create tray icon", ex);
            return null;
        }
    }

    private bool _draggingOrDown() => _mouseDown;

    private void ApplyZOrder(bool topMost, bool activate)
    {
        if (!IsHandleCreated || IsDisposed)
            return;

        const uint SwpNoSize = 0x0001;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoActivate = 0x0010;
        const uint SwpShowWindow = 0x0040;

        IntPtr insertAfter = topMost ? new IntPtr(-1) : new IntPtr(-2);
        uint flags = SwpNoMove | SwpNoSize | SwpShowWindow;
        if (!activate)
            flags |= SwpNoActivate;

        SetWindowPos(Handle, insertAfter, 0, 0, 0, 0, flags);
    }

    private void SaveCurrentSettings()
    {
        WidgetSettings.Save(new WidgetSettings
        {
            X = Left,
            Y = Top,
            AlwaysOnTop = TopMost,
            ResetAlertsEnabled = _resetAlertsEnabled,
            ScalePercent = _scalePercent,
            ActiveProvider = _activeProvider.ToString(),
            EnabledProviders = _enabledProviders.Select(p => p.ToString()).ToList()
        });
    }

    private ProviderViewState GetActiveViewState() =>
        _providerStates[_activeProvider];

    private void RefreshHoverText()
    {
        ProviderViewState view = GetActiveViewState();
        string providerLabel = GetProviderDisplayName(_activeProvider);
        UsageProvider? nextProvider = GetNextEnabledProvider();
        string? switchHint = nextProvider is not null
            ? $"Click to switch to {GetProviderDisplayName(nextProvider.Value)}"
            : null;

        var lines = new List<string>();

        if (view.State == WidgetState.Error)
        {
            lines.Add($"{providerLabel} usage unavailable");
            lines.Add(view.ErrorMessage ?? "Unknown error");
        }
        else if (view.Snapshot is null)
        {
            lines.Add($"Loading {providerLabel} usage…");
        }
        else
        {
            lines.Add(providerLabel);
            lines.Add(BuildResetLine("5h", view.Snapshot.FiveHour));
            lines.Add(BuildResetLine("Weekly", view.Snapshot.Weekly));
        }

        if (switchHint is not null)
            lines.Add(switchHint);

        _toolTip.SetToolTip(this, string.Join(Environment.NewLine, lines));
    }

    private static string GetProviderDisplayName(UsageProvider provider) => provider switch
    {
        UsageProvider.Antigravity => "AGY",
        UsageProvider.Claude => "Claude",
        _ => "Codex"
    };

    private static string BuildResetLine(
        string label,
        UsageWindow? window)
    {
        if (window?.ResetsAt is null)
            return $"{label} Reset: unavailable";

        string countdown = FormatCountdown(window.ResetsAt.Value);
        return $"{label} Reset: {countdown}";
    }

    private static string FormatCountdown(DateTimeOffset resetAt)
    {
        TimeSpan remaining = resetAt - DateTimeOffset.Now;

        if (remaining <= TimeSpan.Zero)
            return "due now";

        if (remaining.TotalDays >= 1)
        {
            return $"{(int)remaining.TotalDays}d " +
                   $"{remaining.Hours}h {remaining.Minutes}m";
        }

        if (remaining.TotalHours >= 1)
            return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";

        return $"{Math.Max(0, remaining.Minutes)}m";
    }

    private static string FormatPercent(UsageWindow? window)
    {
        return window is null
            ? "--"
            : $"{window.RemainingPercent:0.#}%";
    }

    private static GraphicsPath RoundedRect(
        RectangleF bounds,
        float radius)
    {
        float diameter = radius * 2f;
        var path = new GraphicsPath();

        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();

        return path;
    }

    private void DragMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;

        _mouseDown = true;
        _didDrag = false;
        _dragStartCursor = Cursor.Position;
        _dragStartLocation = Location;
        RenderLayeredWindow();
    }

    private void DragMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_mouseDown)
            return;

        Point cursor = Cursor.Position;
        int dx = cursor.X - _dragStartCursor.X;
        int dy = cursor.Y - _dragStartCursor.Y;

        if (!_didDrag &&
            (Math.Abs(dx) >= DragThresholdPx || Math.Abs(dy) >= DragThresholdPx))
        {
            _didDrag = true;
            Cursor = Cursors.SizeAll;
        }

        if (_didDrag)
        {
            Location = new Point(
                _dragStartLocation.X + dx,
                _dragStartLocation.Y + dy);
        }
    }

    private void DragMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_mouseDown)
            return;

        bool wasDrag = _didDrag;
        _mouseDown = false;
        _didDrag = false;
        Cursor = Cursors.Hand;

        if (wasDrag)
        {
            Location = ClampToVisibleArea(Location);
            SaveCurrentSettings();
            RenderLayeredWindow();
        }
        else
        {
            ClearResetEffect();
            ToggleProvider();
        }
    }

    private Point ClampToVisibleArea(Point location)
    {
        Rectangle widgetRect = new(location.X, location.Y, Width, Height);
        Screen screen = Screen.FromRectangle(widgetRect);
        Rectangle area = screen.WorkingArea;

        int x = Math.Clamp(
            location.X,
            area.Left,
            Math.Max(area.Left, area.Right - Width));
        int y = Math.Clamp(
            location.Y,
            area.Top,
            Math.Max(area.Top, area.Bottom - Height));

        return new Point(x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _alertAnimTimer.Stop();
            _alertAnimTimer.Dispose();
            _codexMarkRenderer?.Dispose();
            _antigravityMarkRenderer?.Dispose();
            _claudeMarkRenderer?.Dispose();
            _labelFont.Dispose();
            _valueFont.Dispose();
            _toolTip.Dispose();
            _menu.Dispose();
        }

        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int valueSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref NativePoint pptDst,
        ref NativeSize psize,
        IntPtr hdcSrc,
        ref NativePoint pptSrc,
        uint crKey,
        ref BlendFunction pblend,
        uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;

        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;

        public NativeSize(int width, int height)
        {
            Width = width;
            Height = height;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    private sealed class ProviderViewState
    {
        public WidgetState State { get; set; } = WidgetState.Loading;
        public UsageSnapshot? Snapshot { get; set; }
        public string? ErrorMessage { get; set; }
    }

    private enum WidgetState
    {
        Loading,
        Live,
        Error
    }
}

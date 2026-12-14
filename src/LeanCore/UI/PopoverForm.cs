using LeanCore.Core;
using LeanCore.Services;

namespace LeanCore.UI;

public sealed class PopoverForm : Form
{
    private sealed class DoubleBufferedListView : ListView
    {
        public DoubleBufferedListView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    private static readonly Color BgDark = Color.FromArgb(20, 22, 28);
    private static readonly Color SurfaceDark = Color.FromArgb(30, 33, 42);
    private static readonly Color BorderDark = Color.FromArgb(52, 58, 74);
    private static readonly Color AccentGreen = Color.FromArgb(74, 222, 128);
    private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    private readonly LeanCoreEngine _engine;
    private readonly ConfigService _configService;
    private readonly StartupAuditorService _startupAuditor;

    private readonly Button _tabActiveBtn;
    private readonly Button _tabStartupBtn;
    private readonly Button _tabSettingsBtn;
    private readonly Label _headerMetricsLabel;

    private readonly Panel _activePanel;
    private readonly Panel _startupPanel;
    private readonly Panel _settingsPanel;

    private readonly DoubleBufferedListView _processList;
    private readonly Button _alwaysThrottleBtn;
    private readonly Button _whitelistBtn;
    private readonly Button _endSafeBtn;
    private readonly Button _boostNowBtn;
    private readonly Label _statusBanner;

    private readonly DoubleBufferedListView _startupList;
    private readonly Button _toggleStartupBtn;
    private readonly Button _refreshStartupBtn;
    private readonly Label _startupStatusLabel;

    private readonly TrackBar _ramThresholdSlider;
    private readonly Label _ramThresholdValueLabel;
    private readonly TrackBar _delaySlider;
    private readonly Label _delayValueLabel;
    private readonly CheckBox _autoFullscreenChk;
    private readonly CheckBox _dryRunChk;
    private readonly CheckBox _startOnBootChk;
    private readonly CheckBox _showPillChk;
    private readonly CheckBox _clickThroughChk;
    private readonly ListBox _rulesListBox;
    private readonly Button _removeRuleBtn;

    private bool _suppressAutoHide;
    private bool _syncingControls;
    private IReadOnlyList<ProcessUiEntry> _currentProcesses = Array.Empty<ProcessUiEntry>();
    private IReadOnlyList<StartupEntry> _currentStartupEntries = Array.Empty<StartupEntry>();

    public event Action<bool>? PillVisibilityChanged;
    public event Action<bool>? PillClickThroughChanged;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public PopoverForm(
        LeanCoreEngine engine,
        ConfigService configService,
        StartupAuditorService startupAuditor)
    {
        _engine = engine;
        _configService = configService;
        _startupAuditor = startupAuditor;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(640, 480);
        BackColor = BgDark;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9f);
        Padding = new Padding(12);

        var headerPanel = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = BgDark };
        var titleLbl = new Label
        {
            Text = "LeanCore",
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            ForeColor = AccentGreen,
            AutoSize = true,
            Location = new Point(2, 6)
        };
        _headerMetricsLabel = new Label
        {
            Text = "CPU 0%  |  RAM 0%  |  0 throttled",
            ForeColor = TextMuted,
            AutoSize = true,
            Location = new Point(92, 9)
        };
        var closeBtn = CreateFlatButton("✕", 30, 26);
        closeBtn.Location = new Point(Width - 54, 4);
        closeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        closeBtn.Click += (_, _) => Hide();

        headerPanel.Controls.Add(titleLbl);
        headerPanel.Controls.Add(_headerMetricsLabel);
        headerPanel.Controls.Add(closeBtn);

        var tabBar = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = BgDark, Padding = new Padding(0, 2, 0, 6) };
        _tabActiveBtn = CreateTabButton("Active Optimizations", 0);
        _tabStartupBtn = CreateTabButton("Startup Auditor", 156);
        _tabSettingsBtn = CreateTabButton("Settings & Rules", 292);
        tabBar.Controls.AddRange(new Control[] { _tabActiveBtn, _tabStartupBtn, _tabSettingsBtn });

        var contentHost = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };

        _activePanel = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };
        _processList = new DoubleBufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            BackColor = SurfaceDark,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        _processList.Columns.Add("Process", 210);
        _processList.Columns.Add("PID", 65);
        _processList.Columns.Add("CPU %", 65);
        _processList.Columns.Add("RAM (MB)", 85);
        _processList.Columns.Add("State", 160);
        _processList.SelectedIndexChanged += (_, _) => UpdateProcessActionButtons();

        var actionBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 6, 0, 0),
            BackColor = BgDark
        };
        _alwaysThrottleBtn = CreateFlatButton("Always Throttle", 122, 28);
        _whitelistBtn = CreateFlatButton("Whitelist", 92, 28);
        _endSafeBtn = CreateFlatButton("End Safe", 88, 28);
        _boostNowBtn = CreateAccentButton("⚡ Focus Boost", 118, 28);

        _alwaysThrottleBtn.Click += OnToggleAlwaysThrottle;
        _whitelistBtn.Click += OnToggleWhitelist;
        _endSafeBtn.Click += OnEndSafeClicked;
        _boostNowBtn.Click += (_, _) => _engine.FocusBoost();

        actionBar.Controls.AddRange(new Control[] { _alwaysThrottleBtn, _whitelistBtn, _endSafeBtn, _boostNowBtn });

        _statusBanner = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 24,
            ForeColor = TextMuted,
            Text = "Ready. Layer 3 Dry-Run mode is enabled by default for safe review.",
            TextAlign = ContentAlignment.MiddleLeft
        };

        _activePanel.Controls.Add(_processList);
        _activePanel.Controls.Add(actionBar);
        _activePanel.Controls.Add(_statusBanner);

        _startupPanel = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, Visible = false };
        _startupList = new DoubleBufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            BackColor = SurfaceDark,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        _startupList.Columns.Add("Name", 150);
        _startupList.Columns.Add("Status", 80);
        _startupList.Columns.Add("Location", 130);
        _startupList.Columns.Add("Command", 230);
        _startupList.SelectedIndexChanged += (_, _) => UpdateStartupButtons();

        var startupBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            Padding = new Padding(0, 6, 0, 0),
            BackColor = BgDark
        };
        _toggleStartupBtn = CreateFlatButton("Disable Selected", 130, 28);
        _refreshStartupBtn = CreateFlatButton("Refresh", 90, 28);
        _toggleStartupBtn.Click += OnToggleStartupEntry;
        _refreshStartupBtn.Click += (_, _) => LoadStartupEntries();
        startupBar.Controls.AddRange(new Control[] { _toggleStartupBtn, _refreshStartupBtn });

        _startupStatusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 24,
            ForeColor = TextMuted,
            Text = "Reads HKCU/HKLM Run keys and Windows Startup folders.",
            TextAlign = ContentAlignment.MiddleLeft
        };
        _startupPanel.Controls.Add(_startupList);
        _startupPanel.Controls.Add(startupBar);
        _startupPanel.Controls.Add(_startupStatusLabel);

        _settingsPanel = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, Visible = false, AutoScroll = true };

        _ramThresholdSlider = new TrackBar
        {
            Minimum = 70,
            Maximum = 90,
            TickFrequency = 5,
            Location = new Point(195, 8),
            Width = 240
        };
        _ramThresholdValueLabel = new Label { Location = new Point(445, 12), AutoSize = true, ForeColor = AccentGreen };

        _delaySlider = new TrackBar
        {
            Minimum = 30,
            Maximum = 300,
            SmallChange = 15,
            LargeChange = 30,
            TickFrequency = 30,
            Location = new Point(195, 56),
            Width = 240
        };
        _delayValueLabel = new Label { Location = new Point(445, 60), AutoSize = true, ForeColor = AccentGreen };

        _ramThresholdSlider.Scroll += (_, _) => OnSettingsSliderChanged();
        _delaySlider.Scroll += (_, _) => OnSettingsSliderChanged();

        _autoFullscreenChk = CreateCheckBox("Auto-Boost on Full-Screen Game/App", 8, 108);
        _dryRunChk = CreateCheckBox("Dry-Run / Safe Review Mode (Layer 3)", 8, 136);
        _startOnBootChk = CreateCheckBox("Start on Windows Boot (Task Scheduler, Silent UAC)", 8, 164);
        _showPillChk = CreateCheckBox("Show Translucent Mini Pill (Ctrl+Shift+K)", 320, 108);
        _clickThroughChk = CreateCheckBox("Click-Through Lock (Ctrl+Shift+L)", 320, 136);

        _autoFullscreenChk.CheckedChanged += (_, _) => OnSettingCheckChanged();
        _dryRunChk.CheckedChanged += (_, _) => OnSettingCheckChanged();
        _showPillChk.CheckedChanged += (_, _) => OnPillVisibilityCheckChanged();
        _clickThroughChk.CheckedChanged += (_, _) => OnClickThroughCheckChanged();
        _startOnBootChk.CheckedChanged += (_, _) => OnStartOnBootChanged();

        var rulesHeader = new Label
        {
            Text = "Persisted Rules (Always EcoQoS / Whitelist / Respawn-Guarded):",
            ForeColor = TextMuted,
            AutoSize = true,
            Location = new Point(8, 200)
        };

        _rulesListBox = new ListBox
        {
            Location = new Point(8, 224),
            Size = new Size(460, 130),
            BackColor = SurfaceDark,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };

        _removeRuleBtn = CreateFlatButton("Remove Rule", 110, 28);
        _removeRuleBtn.Location = new Point(478, 224);
        _removeRuleBtn.Click += OnRemoveSelectedRule;

        _settingsPanel.Controls.AddRange(new Control[]
        {
            new Label { Text = "RAM Trim Threshold (70%-90%):", ForeColor = TextPrimary, AutoSize = true, Location = new Point(8, 12) },
            _ramThresholdSlider,
            _ramThresholdValueLabel,
            new Label { Text = "Background Throttle Delay:", ForeColor = TextPrimary, AutoSize = true, Location = new Point(8, 60) },
            _delaySlider,
            _delayValueLabel,
            _autoFullscreenChk,
            _dryRunChk,
            _startOnBootChk,
            _showPillChk,
            _clickThroughChk,
            rulesHeader,
            _rulesListBox,
            _removeRuleBtn
        });

        contentHost.Controls.Add(_activePanel);
        contentHost.Controls.Add(_startupPanel);
        contentHost.Controls.Add(_settingsPanel);

        Controls.Add(contentHost);
        Controls.Add(tabBar);
        Controls.Add(headerPanel);

        _tabActiveBtn.Click += (_, _) => SelectTab(0);
        _tabStartupBtn.Click += (_, _) => SelectTab(1);
        _tabSettingsBtn.Click += (_, _) => SelectTab(2);

        SelectTab(0);
        SyncSettingsFromConfig();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmHelper.ApplyDarkRoundedWindow(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(BorderDark, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_suppressAutoHide && Visible)
        {
            Hide();
        }
    }

    public void ShowNear(Point? anchorPoint)
    {
        SyncSettingsFromConfig();
        LoadStartupEntries();
        UpdateTelemetry(_engine.LatestTelemetry);

        Rectangle wa = Screen.FromPoint(anchorPoint ?? Cursor.Position).WorkingArea;
        int x = anchorPoint.HasValue ? anchorPoint.Value.X - Width + 276 : wa.Right - Width - 16;
        int y = anchorPoint.HasValue ? anchorPoint.Value.Y - Height - 8 : wa.Bottom - Height - 16;

        if (y < wa.Top) y = anchorPoint.HasValue ? anchorPoint.Value.Y + 42 : wa.Top + 16;
        x = Math.Clamp(x, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
        y = Math.Clamp(y, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - Height - 8));

        Location = new Point(x, y);
        Show();
        Activate();
    }

    public void UpdateTelemetry(SystemTelemetry telemetry)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateTelemetry(telemetry));
            return;
        }

        _headerMetricsLabel.Text =
            $"CPU {telemetry.CpuPercent:0}%  |  RAM {telemetry.RamPercent}% ({telemetry.AvailableRamMb} MB free)  |  {telemetry.ThrottledCount} throttled";

        if (!Visible && _processList.Items.Count > 0) return;

        _currentProcesses = telemetry.TopProcesses;
        uint? selectedPid = GetSelectedPid();

        _processList.BeginUpdate();
        try
        {
            _processList.Items.Clear();
            foreach (ProcessUiEntry p in _currentProcesses)
            {
                var item = new ListViewItem(p.ProcessName) { Tag = p };
                item.SubItems.Add(p.Pid.ToString());
                item.SubItems.Add($"{p.CpuPercent:0.0}");
                item.SubItems.Add($"{p.RamMb:0.0}");
                item.SubItems.Add(FormatState(p));

                item.ForeColor = p.State switch
                {
                    ProcessOptimizationState.EcoQoS => AccentGreen,
                    ProcessOptimizationState.Foreground => Color.FromArgb(96, 165, 250),
                    ProcessOptimizationState.Shielded => TextMuted,
                    ProcessOptimizationState.DryRunCandidate => Color.FromArgb(250, 204, 21),
                    ProcessOptimizationState.RespawnGuarded => Color.FromArgb(248, 113, 113),
                    _ => TextPrimary
                };

                _processList.Items.Add(item);
                if (selectedPid.HasValue && p.Pid == selectedPid.Value)
                {
                    item.Selected = true;
                }
            }
        }
        finally
        {
            _processList.EndUpdate();
        }

        UpdateProcessActionButtons();
    }

    public void ShowNotificationBanner(EngineNotification notification)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowNotificationBanner(notification));
            return;
        }

        _statusBanner.ForeColor = notification.Severity switch
        {
            NotificationSeverity.Warning => Color.FromArgb(250, 204, 21),
            NotificationSeverity.Action => AccentGreen,
            _ => TextMuted
        };
        _statusBanner.Text = $"{notification.Title}: {notification.Message}";
    }

    public void SyncQuickToggles(bool showPill, bool clickThrough)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SyncQuickToggles(showPill, clickThrough));
            return;
        }

        _syncingControls = true;
        _showPillChk.Checked = showPill;
        _clickThroughChk.Checked = clickThrough;
        _syncingControls = false;
    }

    private void SelectTab(int index)
    {
        _activePanel.Visible = index == 0;
        _startupPanel.Visible = index == 1;
        _settingsPanel.Visible = index == 2;

        StyleTabButton(_tabActiveBtn, index == 0);
        StyleTabButton(_tabStartupBtn, index == 1);
        StyleTabButton(_tabSettingsBtn, index == 2);

        if (index == 1) LoadStartupEntries();
        if (index == 2) SyncSettingsFromConfig();
    }

    private void SyncSettingsFromConfig()
    {
        _syncingControls = true;
        try
        {
            LeanCoreConfig cfg = _configService.Current;
            _ramThresholdSlider.Value = Math.Clamp(cfg.RamTrimThresholdPercent, 70, 90);
            _ramThresholdValueLabel.Text = $"{_ramThresholdSlider.Value}%";

            _delaySlider.Value = Math.Clamp(cfg.BackgroundThrottleDelaySeconds, 30, 300);
            _delayValueLabel.Text = FormatDelay(_delaySlider.Value);

            _autoFullscreenChk.Checked = cfg.AutoBoostOnFullscreen;
            _dryRunChk.Checked = cfg.DryRunMode;
            _showPillChk.Checked = cfg.ShowMiniPill;
            _clickThroughChk.Checked = cfg.PillClickThrough;

            bool taskRegistered = StartupTaskService.IsTaskRegistered();
            _startOnBootChk.Checked = taskRegistered;
            if (cfg.StartOnWindowsBoot != taskRegistered)
            {
                _configService.Update(c => c.StartOnWindowsBoot = taskRegistered);
            }

            RefreshRulesListBox();
        }
        finally
        {
            _syncingControls = false;
        }
    }

    private void RefreshRulesListBox()
    {
        _rulesListBox.Items.Clear();
        LeanCoreConfig cfg = _configService.Current;
        foreach (string p in cfg.AlwaysEcoQoSProcesses) _rulesListBox.Items.Add($"[Always EcoQoS] {p}");
        foreach (string p in cfg.WhitelistedProcesses) _rulesListBox.Items.Add($"[Whitelist] {p}");
        foreach (string p in cfg.RespawnGuardedPaths) _rulesListBox.Items.Add($"[Respawn Guarded] {p}");
    }

    private void LoadStartupEntries()
    {
        _currentStartupEntries = _startupAuditor.GetStartupEntries();
        _startupList.BeginUpdate();
        try
        {
            _startupList.Items.Clear();
            foreach (StartupEntry entry in _currentStartupEntries)
            {
                var item = new ListViewItem(entry.Name) { Tag = entry };
                item.SubItems.Add(entry.IsEnabled ? "Enabled" : "Disabled");
                item.SubItems.Add(entry.Location);
                item.SubItems.Add(entry.Command);
                item.ForeColor = entry.IsEnabled ? TextPrimary : TextMuted;
                _startupList.Items.Add(item);
            }
        }
        finally
        {
            _startupList.EndUpdate();
        }
        UpdateStartupButtons();
    }

    private void OnToggleAlwaysThrottle(object? sender, EventArgs e)
    {
        ProcessUiEntry? selected = GetSelectedProcess();
        if (selected == null) return;

        string key = !string.IsNullOrEmpty(selected.ExecutablePath) ? selected.ExecutablePath : selected.ProcessName;
        if (selected.IsAlwaysEcoQoS)
        {
            _engine.RemoveAlwaysEcoQoS(selected.ProcessName);
            _engine.RemoveAlwaysEcoQoS(key);
            _statusBanner.Text = $"Removed Always Throttle rule for {selected.ProcessName}.";
        }
        else
        {
            _engine.AddAlwaysEcoQoS(selected.ProcessName);
            _statusBanner.Text = $"Persisted Always EcoQoS rule for {selected.ProcessName}.";
        }
        RefreshRulesListBox();
    }

    private void OnToggleWhitelist(object? sender, EventArgs e)
    {
        ProcessUiEntry? selected = GetSelectedProcess();
        if (selected == null) return;

        string key = !string.IsNullOrEmpty(selected.ExecutablePath) ? selected.ExecutablePath : selected.ProcessName;
        if (selected.IsWhitelisted)
        {
            _engine.RemoveWhitelist(selected.ProcessName);
            _engine.RemoveWhitelist(key);
            _statusBanner.Text = $"Removed {selected.ProcessName} from Whitelist.";
        }
        else
        {
            _engine.AddWhitelist(selected.ProcessName);
            _statusBanner.Text = $"Whitelisted {selected.ProcessName} (exempt from throttling/trimming/killing).";
        }
        RefreshRulesListBox();
    }

    private void OnEndSafeClicked(object? sender, EventArgs e)
    {
        ProcessUiEntry? selected = GetSelectedProcess();
        if (selected == null) return;

        (bool ok, string msg) = _engine.TryEndProcessSafely(selected.Pid);
        _statusBanner.ForeColor = ok ? AccentGreen : Color.FromArgb(250, 204, 21);
        _statusBanner.Text = msg;
    }

    private void OnToggleStartupEntry(object? sender, EventArgs e)
    {
        if (_startupList.SelectedItems.Count == 0) return;
        if (_startupList.SelectedItems[0].Tag is not StartupEntry entry) return;

        (bool ok, string msg) = _startupAuditor.SetEntryEnabled(entry, !entry.IsEnabled);
        _startupStatusLabel.ForeColor = ok ? AccentGreen : Color.FromArgb(250, 204, 21);
        _startupStatusLabel.Text = msg;
        LoadStartupEntries();
    }

    private void OnSettingsSliderChanged()
    {
        if (_syncingControls) return;
        _ramThresholdValueLabel.Text = $"{_ramThresholdSlider.Value}%";
        _delayValueLabel.Text = FormatDelay(_delaySlider.Value);

        _configService.Update(cfg =>
        {
            cfg.RamTrimThresholdPercent = _ramThresholdSlider.Value;
            cfg.BackgroundThrottleDelaySeconds = _delaySlider.Value;
        });
    }

    private void OnSettingCheckChanged()
    {
        if (_syncingControls) return;
        _configService.Update(cfg =>
        {
            cfg.AutoBoostOnFullscreen = _autoFullscreenChk.Checked;
            cfg.DryRunMode = _dryRunChk.Checked;
        });
    }

    private void OnPillVisibilityCheckChanged()
    {
        if (_syncingControls) return;
        bool visible = _showPillChk.Checked;
        _configService.Update(cfg => cfg.ShowMiniPill = visible);
        PillVisibilityChanged?.Invoke(visible);
    }

    private void OnClickThroughCheckChanged()
    {
        if (_syncingControls) return;
        bool locked = _clickThroughChk.Checked;
        _configService.Update(cfg => cfg.PillClickThrough = locked);
        PillClickThroughChanged?.Invoke(locked);
    }

    private void OnStartOnBootChanged()
    {
        if (_syncingControls) return;
        bool desired = _startOnBootChk.Checked;

        _suppressAutoHide = true;
        try
        {
            (bool ok, string msg) = StartupTaskService.SetStartOnBoot(desired);
            if (!ok)
            {
                _syncingControls = true;
                _startOnBootChk.Checked = !desired;
                _syncingControls = false;
                _statusBanner.ForeColor = Color.FromArgb(250, 204, 21);
                _statusBanner.Text = msg;
                return;
            }

            _configService.Update(cfg => cfg.StartOnWindowsBoot = desired);
            _statusBanner.ForeColor = AccentGreen;
            _statusBanner.Text = msg;
        }
        finally
        {
            _suppressAutoHide = false;
        }
    }

    private void OnRemoveSelectedRule(object? sender, EventArgs e)
    {
        if (_rulesListBox.SelectedItem is not string text) return;
        if (text.StartsWith("[Always EcoQoS] ", StringComparison.Ordinal))
        {
            _engine.RemoveAlwaysEcoQoS(text["[Always EcoQoS] ".Length..]);
        }
        else if (text.StartsWith("[Whitelist] ", StringComparison.Ordinal))
        {
            _engine.RemoveWhitelist(text["[Whitelist] ".Length..]);
        }
        else if (text.StartsWith("[Respawn Guarded] ", StringComparison.Ordinal))
        {
            string val = text["[Respawn Guarded] ".Length..];
            _configService.Update(cfg => cfg.RespawnGuardedPaths.RemoveAll(x => x.Equals(val, StringComparison.OrdinalIgnoreCase)));
        }
        RefreshRulesListBox();
    }

    private ProcessUiEntry? GetSelectedProcess() =>
        _processList.SelectedItems.Count > 0 ? _processList.SelectedItems[0].Tag as ProcessUiEntry : null;

    private uint? GetSelectedPid() => GetSelectedProcess()?.Pid;

    private void UpdateProcessActionButtons()
    {
        ProcessUiEntry? p = GetSelectedProcess();
        bool canAct = p != null && p.State != ProcessOptimizationState.Shielded;
        _alwaysThrottleBtn.Enabled = canAct;
        _whitelistBtn.Enabled = canAct;
        _endSafeBtn.Enabled = canAct && p!.State != ProcessOptimizationState.Foreground;

        if (p != null)
        {
            _alwaysThrottleBtn.Text = p.IsAlwaysEcoQoS ? "Un-Throttle" : "Always Throttle";
            _whitelistBtn.Text = p.IsWhitelisted ? "Un-Whitelist" : "Whitelist";
        }
    }

    private void UpdateStartupButtons()
    {
        if (_startupList.SelectedItems.Count > 0 && _startupList.SelectedItems[0].Tag is StartupEntry entry)
        {
            _toggleStartupBtn.Enabled = true;
            _toggleStartupBtn.Text = entry.IsEnabled ? "Disable Selected" : "Enable Selected";
        }
        else
        {
            _toggleStartupBtn.Enabled = false;
        }
    }

    private static string FormatState(ProcessUiEntry p)
    {
        if (p.State == ProcessOptimizationState.Shielded && !string.IsNullOrEmpty(p.ShieldReason))
        {
            return $"Shielded ({p.ShieldReason})";
        }
        return p.State.ToString();
    }

    private static string FormatDelay(int seconds)
    {
        if (seconds < 60) return $"{seconds}s";
        int m = seconds / 60;
        int s = seconds % 60;
        return s == 0 ? $"{m}m" : $"{m}m {s}s";
    }

    private static Button CreateTabButton(string text, int x)
    {
        return new Button
        {
            Text = text,
            Location = new Point(x, 2),
            Size = new Size(text.Length * 7 + 30, 28),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
    }

    private static void StyleTabButton(Button btn, bool active)
    {
        btn.BackColor = active ? Color.FromArgb(42, 48, 62) : SurfaceDark;
        btn.ForeColor = active ? AccentGreen : TextMuted;
        btn.FlatAppearance.BorderColor = active ? AccentGreen : BorderDark;
        btn.FlatAppearance.BorderSize = 1;
    }

    private static Button CreateFlatButton(string text, int width, int height)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = SurfaceDark,
            ForeColor = TextPrimary,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = BorderDark;
        return btn;
    }

    private static Button CreateAccentButton(string text, int width, int height)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(22, 101, 52),
            ForeColor = Color.FromArgb(220, 252, 231),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = AccentGreen;
        return btn;
    }

    private static CheckBox CreateCheckBox(string text, int x, int y)
    {
        return new CheckBox
        {
            Text = text,
            Location = new Point(x, y),
            AutoSize = true,
            ForeColor = TextPrimary
        };
    }
}

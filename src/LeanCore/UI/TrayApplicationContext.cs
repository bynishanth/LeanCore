using LeanCore.Core;
using LeanCore.Core.EcoQoS;
using LeanCore.Services;

namespace LeanCore.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private sealed class HotkeyMessageWindow : NativeWindow, IDisposable
    {
        private const int HotkeyToggleClickThrough = 1001;
        private const int HotkeyTogglePill = 1002;

        public event Action? ToggleClickThroughPressed;
        public event Action? TogglePillPressed;

        public HotkeyMessageWindow()
        {
            CreateHandle(new CreateParams());
            uint mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT;
            NativeMethods.RegisterHotKey(Handle, HotkeyToggleClickThrough, mods, (uint)Keys.L);
            NativeMethods.RegisterHotKey(Handle, HotkeyTogglePill, mods, (uint)Keys.K);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HotkeyToggleClickThrough) ToggleClickThroughPressed?.Invoke();
                else if (id == HotkeyTogglePill) TogglePillPressed?.Invoke();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(Handle, HotkeyToggleClickThrough);
                NativeMethods.UnregisterHotKey(Handle, HotkeyTogglePill);
                DestroyHandle();
            }
        }
    }

    private readonly ConfigService _configService;
    private readonly PowerAndSessionService _powerSession;
    private readonly ForegroundTracker _foregroundTracker;
    private readonly LeanCoreEngine _engine;
    private readonly MiniPillForm _miniPill;
    private PopoverForm? _popover;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _leafIcon;
    private readonly HotkeyMessageWindow _hotkeyWindow;
    private readonly System.Windows.Forms.Timer _startupTrimTimer;

    public TrayApplicationContext(ConfigService configService)
    {
        _configService = configService;
        _powerSession = new PowerAndSessionService();
        _foregroundTracker = new ForegroundTracker();

        _engine = new LeanCoreEngine(
            _configService,
            new Win32ProcessProvider(),
            new Win32MemoryStatusProvider(),
            new Win32ProcessController(),
            new CoreAudioSessionDetector(),
            _powerSession,
            _foregroundTracker);

        _engine.ShouldPopulateProcessList = () => _popover != null && _popover.Visible;

        Point? savedPos = _configService.Current.PillX.HasValue && _configService.Current.PillY.HasValue
            ? new Point(_configService.Current.PillX.Value, _configService.Current.PillY.Value)
            : null;

        _miniPill = new MiniPillForm(savedPos, _configService.Current.PillClickThrough);

        _leafIcon = DwmHelper.CreateLeafTrayIcon();
        _trayIcon = new NotifyIcon
        {
            Icon = _leafIcon,
            Text = "LeanCore — CPU & RAM Optimizer",
            Visible = true,
            ContextMenuStrip = BuildContextMenu()
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                TogglePopover(null);
            }
        };

        _hotkeyWindow = new HotkeyMessageWindow();
        _hotkeyWindow.ToggleClickThroughPressed += ToggleClickThrough;
        _hotkeyWindow.TogglePillPressed += TogglePillVisibility;

        WireEvents();
        _engine.Start();

        if (_configService.Current.ShowMiniPill)
        {
            _miniPill.Show();
        }

        _startupTrimTimer = new System.Windows.Forms.Timer { Interval = 6500 };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer.Stop();
            _startupTrimTimer.Dispose();
            TrimSelfWorkingSet();
        };
        _startupTrimTimer.Start();
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open LeanCore", null, (_, _) => TogglePopover(null));
        menu.Items.Add("Focus Boost Now", null, (_, _) => _engine.FocusBoost());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Show / Hide Pill (Ctrl+Shift+K)", null, (_, _) => TogglePillVisibility());
        menu.Items.Add("Lock Click-Through (Ctrl+Shift+L)", null, (_, _) => ToggleClickThrough());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit LeanCore", null, (_, _) => ExitThread());
        return menu;
    }

    private void WireEvents()
    {
        _engine.TelemetryUpdated += t =>
        {
            _miniPill.UpdateTelemetry(t);
            if (_popover is { Visible: true })
            {
                _popover.UpdateTelemetry(t);
            }
            _trayIcon.Text = $"LeanCore — CPU {t.CpuPercent:0}% | RAM {t.RamPercent}% | {t.ThrottledCount} EcoQoS";
        };

        _engine.NotificationReceived += n =>
        {
            _popover?.ShowNotificationBanner(n);
            if (n.Severity == NotificationSeverity.Warning)
            {
                _trayIcon.ShowBalloonTip(4000, n.Title, n.Message, ToolTipIcon.Warning);
            }
        };

        _miniPill.BoostRequested += () => _engine.FocusBoost();
        _miniPill.PopoverRequested += () => TogglePopover(_miniPill.Location);
        _miniPill.PositionChanged += pos => _configService.Update(cfg =>
        {
            cfg.PillX = pos.X;
            cfg.PillY = pos.Y;
        });
    }

    private PopoverForm EnsurePopover()
    {
        if (_popover != null) return _popover;

        _popover = new PopoverForm(_engine, _configService, new StartupAuditorService());
        _popover.PillVisibilityChanged += SetPillVisibility;
        _popover.PillClickThroughChanged += SetClickThrough;
        _popover.VisibleChanged += (_, _) =>
        {
            if (!_popover.Visible)
            {
                TrimSelfWorkingSet();
            }
        };
        return _popover;
    }

    private void TogglePopover(Point? anchor)
    {
        if (_popover is { Visible: true })
        {
            _popover.Hide();
            return;
        }

        PopoverForm popover = EnsurePopover();
        _engine.RefreshNow();
        popover.ShowNear(anchor);
    }

    private void TogglePillVisibility()
    {
        bool next = !_configService.Current.ShowMiniPill;
        _configService.Update(cfg => cfg.ShowMiniPill = next);
        SetPillVisibility(next);
        _popover?.SyncQuickToggles(next, _configService.Current.PillClickThrough);
    }

    private void SetPillVisibility(bool visible)
    {
        if (visible && !_miniPill.Visible) _miniPill.Show();
        else if (!visible && _miniPill.Visible) _miniPill.Hide();
    }

    private void ToggleClickThrough()
    {
        bool next = !_configService.Current.PillClickThrough;
        _configService.Update(cfg => cfg.PillClickThrough = next);
        SetClickThrough(next);
        _popover?.SyncQuickToggles(_configService.Current.ShowMiniPill, next);
    }

    private void SetClickThrough(bool locked)
    {
        _miniPill.SetClickThrough(locked);
    }

    private static void TrimSelfWorkingSet()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        IntPtr self = NativeMethods.GetCurrentProcess();
        NativeMethods.EmptyWorkingSet(self);
        NativeMethods.SetProcessWorkingSetSizeEx(self, new IntPtr(2 * 1024 * 1024), new IntPtr(17 * 1024 * 1024), 0x4);
    }

    protected override void ExitThreadCore()
    {
        _trayIcon.Visible = false;
        _startupTrimTimer.Dispose();
        _hotkeyWindow.Dispose();
        _engine.Dispose();
        _foregroundTracker.Dispose();
        _powerSession.Dispose();
        _miniPill.Dispose();
        _popover?.Dispose();
        _trayIcon.Dispose();
        _leafIcon.Dispose();
        base.ExitThreadCore();
    }
}

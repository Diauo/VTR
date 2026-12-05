using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

public enum TrayVisualState { Idle, Broadcast, Tx, Offline, Mute }

/// <summary>
/// 系统托盘五态控制器：
/// 优先级：紧急静音/SAFE_OFF/禁言 > 离线/重连 > 发射中(含临时频道) > 广播中 > 正常待机。
/// 仅在状态或提示文本发生变化时更新 NotifyIcon，零每帧分配。
/// </summary>
internal sealed class VtrTrayIcon : IDisposable
{
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _miShow;
    private readonly ToolStripMenuItem _miMute;
    private readonly ToolStripMenuItem _miExit;
    private TrayVisualState? _lastState;
    private string _lastTip = "";
    private bool _lastMuted;
    private bool _lastVisible = true;
    private string _lastLang = "";

    public VtrTrayIcon(Action onShowWindow, Action onToggleWindow, Action onToggleMute, Action onExit)
    {
        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            BackColor = VtrTheme.BgPanel,
            ForeColor = VtrTheme.TextMain,
            Renderer = new DarkMenuRenderer(),
        };

        _miShow = new ToolStripMenuItem(Loc.T("tray.show"));
        _miShow.Click += (_, _) => onToggleWindow();
        _miMute = new ToolStripMenuItem(Loc.T("tray.mute"));
        _miMute.Click += (_, _) => onToggleMute();
        _miExit = new ToolStripMenuItem(Loc.T("tray.exit"));
        _miExit.Click += (_, _) => onExit();

        _menu.Items.Add(_miShow);
        _menu.Items.Add(_miMute);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_miExit);

        _notify = new NotifyIcon
        {
            Icon = VtrAssets.IconOffline ?? SystemIcons.Application,
            Text = Loc.T("tray.tip.offline"),
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notify.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) onShowWindow(); };
        _notify.DoubleClick += (_, _) => onShowWindow();
    }

    public void Update(ShellState s, AppState app, bool windowVisible)
    {
        var next = ResolveState(s, app);
        if (_lastState != next)
        {
            _lastState = next;
            var ic = next switch
            {
                TrayVisualState.Mute => VtrAssets.IconMute,
                TrayVisualState.Offline => VtrAssets.IconOffline,
                TrayVisualState.Tx => VtrAssets.IconTx,
                TrayVisualState.Broadcast => VtrAssets.IconBroadcast,
                _ => VtrAssets.IconApp,
            };
            if (ic != null) _notify.Icon = ic;
        }

        string tip = BuildTooltip(next, s, app);
        if (tip.Length > 63) tip = tip[..62] + "…";
        if (_lastTip != tip)
        {
            _lastTip = tip;
            _notify.Text = tip;
        }

        string lang = Loc.CurrentCode;
        if (_lastLang != lang || _lastVisible != windowVisible || _lastMuted != s.Emergency)
        {
            _lastLang = lang;
            _lastVisible = windowVisible;
            _lastMuted = s.Emergency;
            _miShow.Text = windowVisible ? Loc.T("tray.hide") : Loc.T("tray.show");
            _miMute.Text = s.Emergency ? Loc.T("tray.unmute") : Loc.T("tray.mute");
            _miExit.Text = Loc.T("tray.exit");
        }
    }

    public static TrayVisualState ResolveState(ShellState s, AppState app)
    {
        if (s.Emergency || s.PttSafeOff || app.SelfMuted) return TrayVisualState.Mute;
        if (!app.Connected || app.Reconnecting || s.MediaReconnecting) return TrayVisualState.Offline;
        if (s.Talking || s.IsTempBorrowed) return TrayVisualState.Tx;
        if (s.BroadcastBusy) return TrayVisualState.Broadcast;
        return TrayVisualState.Idle;
    }

    private static string BuildTooltip(TrayVisualState st, ShellState s, AppState app) => st switch
    {
        TrayVisualState.Mute => Loc.T("tray.tip.mute"),
        TrayVisualState.Offline => app.Reconnecting || s.MediaReconnecting ? Loc.T("tray.tip.reconnecting") : Loc.T("tray.tip.offline"),
        TrayVisualState.Tx => Loc.F("tray.tip.tx", s.ChannelName(s.IsTempBorrowed ? s.TempTargetChannel : s.Target)),
        TrayVisualState.Broadcast => Loc.T("tray.tip.bcast"),
        _ => s.Target.Length > 0 ? Loc.F("tray.tip.idle", s.ChannelName(s.Target)) : Loc.T("tray.tip.ready"),
    };

    public void Dispose()
    {
        _notify.Visible = false;
        _notify.Dispose();
        _menu.Dispose();
    }

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Color.White : VtrTheme.TextMain;
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => VtrTheme.BorderStrong;
        public override Color MenuItemBorder => VtrTheme.Accent;
        public override Color MenuItemSelected => VtrTheme.AccentSoft;
        public override Color ToolStripDropDownBackground => VtrTheme.BgPanel;
        public override Color SeparatorDark => VtrTheme.Border;
        public override Color SeparatorLight => VtrTheme.Border;
    }
}

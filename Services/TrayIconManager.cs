using System;
using WinForms = System.Windows.Forms;

namespace TopLyric.Services;

public sealed class TrayIconManager : IDisposable
{
    private readonly MainWindow _win;
    private readonly WinForms.NotifyIcon _notify;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _head;
    private readonly WinForms.ToolStripMenuItem _show;
    private readonly WinForms.ToolStripMenuItem _lock;
    private readonly WinForms.ToolStripMenuItem _demo;
    private readonly WinForms.ToolStripMenuItem _delayMinus;
    private readonly WinForms.ToolStripMenuItem _delayPlus;
    private readonly WinForms.ToolStripMenuItem _delayReset;
    private readonly WinForms.ToolStripMenuItem _settings;
    private readonly WinForms.ToolStripMenuItem _search;
    private readonly WinForms.ToolStripMenuItem _autostart;
    private readonly WinForms.ToolStripMenuItem _exit;
    private readonly System.Drawing.Icon? _icon;

    public TrayIconManager(MainWindow win)
    {
        _win = win;
        _icon = LoadIcon();
        _notify = new WinForms.NotifyIcon
        {
            Icon = _icon ?? System.Drawing.SystemIcons.Application,
            Text = "顶栏歌词 · 屏幕顶部状态栏歌词",
            Visible = true,
        };

        _menu = new WinForms.ContextMenuStrip();
        _head = new WinForms.ToolStripMenuItem("♪ 顶栏歌词") { Enabled = false };
        _show = new WinForms.ToolStripMenuItem("显示歌词");
        _lock = new WinForms.ToolStripMenuItem("锁定（鼠标点击穿透）");
        _demo = new WinForms.ToolStripMenuItem("演示预览");
        _delayMinus = new WinForms.ToolStripMenuItem("歌词延迟 -0.5 秒");
        _delayPlus = new WinForms.ToolStripMenuItem("歌词延迟 +0.5 秒");
        _delayReset = new WinForms.ToolStripMenuItem("歌词延迟归零");
        _settings = new WinForms.ToolStripMenuItem("设置…");
        _search = new WinForms.ToolStripMenuItem("搜索 / 更换歌词…");
        _autostart = new WinForms.ToolStripMenuItem("开机自启");
        _exit = new WinForms.ToolStripMenuItem("退出");

        _show.Click += (_, _) => Post(_win.ToggleShowLyrics);
        _lock.Click += (_, _) => Post(_win.ToggleLock);
        _demo.Click += (_, _) => Post(_win.ToggleDemo);
        _delayMinus.Click += (_, _) => Post(() => _win.AdjustOffset(-500));
        _delayPlus.Click += (_, _) => Post(() => _win.AdjustOffset(500));
        _delayReset.Click += (_, _) => Post(_win.ResetOffset);
        _settings.Click += (_, _) => Post(_win.OpenSettings);
        _search.Click += (_, _) => Post(_win.OpenLyricSearch);
        _autostart.Click += (_, _) => Post(ToggleAutoStart);
        _exit.Click += (_, _) => Post(_win.ExitApp);

        _menu.Items.Add(_head);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_show);
        _menu.Items.Add(_lock);
        _menu.Items.Add(_demo);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_delayMinus);
        _menu.Items.Add(_delayPlus);
        _menu.Items.Add(_delayReset);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_settings);
        _menu.Items.Add(_search);
        _menu.Items.Add(_autostart);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_exit);
        _menu.Opening += (_, _) => RebuildMenu();

        _notify.ContextMenuStrip = _menu;
        _notify.DoubleClick += (_, _) => Post(_win.OpenSettings);
    }

    private static System.Drawing.Icon? LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path)) return System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch { }
        return null;
    }

    private void Post(Action action) => _win.Dispatcher.BeginInvoke(action);

    private void ToggleAutoStart()
    {
        AutoStart.Set(!AutoStart.IsEnabled());
        _win.CommitSettings();
    }

    private void RebuildMenu()
    {
        var s = _win.CurrentSettings;
        var now = _win.DescribeNowPlaying();
        var head = now.Length > 40 ? now[..39] + "…" : now;
        _head.Text = "♪ " + head;
        _show.Checked = s.ShowLyrics;
        _lock.Checked = s.Locked;
        _demo.Checked = s.DemoMode;
        _delayReset.Text = $"歌词延迟归零（当前 {s.LyricOffsetMs:+0;-0;0} ms）";
        _autostart.Checked = AutoStart.IsEnabled();
        var tip = "顶栏歌词 · " + now;
        _notify.Text = tip.Length > 60 ? tip[..60] : tip;
    }

    public void ShowBalloon()
    {
        try
        {
            _notify.ShowBalloonTip(3500, "顶栏歌词已在运行",
                "播放音乐后歌词会贴在屏幕顶部。右键托盘里的 ♪ 图标打开菜单，Ctrl+Alt+L 解锁鼠标操作。",
                WinForms.ToolTipIcon.None);
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            _notify.Visible = false;
            _notify.Dispose();
            _menu.Dispose();
            _icon?.Dispose();
        }
        catch { }
    }
}
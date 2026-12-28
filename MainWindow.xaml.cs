using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TopLyric.Models;
using TopLyric.Services;
using WinForms = System.Windows.Forms;

namespace TopLyric;

public partial class MainWindow : Window
{
    public const double StripH = 34;

    private const double DemoTotalMs = 32000;
    private static readonly (double Ms, string Text)[] DemoLines =
    {
        (0, "晚风轻轻吹过 路灯一盏盏亮起"),
        (4500, "我们沿着河岸 慢慢走回家"),
        (9000, "夜色温柔 连星星都安静下来"),
        (13500, "And I would walk five hundred miles and I would walk five hundred more just to be the man who walks a thousand miles to fall down at your door"),
        (23500, "这一路的风景 都想唱给你听"),
        (27500, "晚风轻轻吹过 路灯一盏盏亮起"),
    };

    private readonly SettingsManager _settings;
    private readonly LyricService _lyrics = new();
    private readonly SmtcService _smtc;
    private readonly DispatcherTimer _tick;
    private readonly DispatcherTimer _debounce;
    private readonly Stopwatch _demoClock = new();

    private IntPtr _hwnd;
    private SettingsWindow? _settingsWindow;
    private LyricSearchWindow? _searchWindow;

    // 歌词状态
    private LyricDocument? _doc;
    private string _docSongKey = "";
    private bool _loading;
    private long _loadStartedTick;
    private bool _nonMusic;
    private string _pendingSongKey = "";
    private CancellationTokenSource? _loadCts;
    private string _displayText = "";

    // 手动指定歌词（SongKey -> 文档）
    private Dictionary<string, LyricDocument> _overrides = new();
    private string OverridesFile => Path.Combine(AppPaths.BaseDir, "overrides.json");

    // 界面状态
    private double _opacityTarget = 1;
    private bool _pillShown;
    private long _forcePillUntil;
    private long _lastPlayingTick;
    private long _lastTopmostTick;
    private string _playGlyph = "";
    private long _lastFullscreenProbe;
    private bool _lastFullscreen;

    // 空状态 / 操作提示（屏幕顶部短提示）
    private string _hintText = "";
    private long _hintUntil;

    // 省电：隐藏时降频 + 释放工作集
    private long _hiddenSince;
    private bool _trimmed;

    // 全局热键注册结果
    private bool _hkL, _hkH, _hkP = true;

    // 解锁后拖动歌词条
    private bool _dragging;
    private double _dragGrabDx;
    private double _dragStartTop;
    private double _dragStartScreenY;

    private AppSettings S => _settings.Current;

    public AppSettings CurrentSettings => S;

    public MainWindow(SettingsManager settings)
    {
        _settings = settings;
        InitializeComponent();

        _smtc = new SmtcService(Dispatcher);
        _smtc.Changed += OnSmtcChanged;

        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += (_, _) => OnTick();

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _debounce.Tick += OnDebounceTick;

        BtnPrev.Click += async (_, _) => await _smtc.SkipPrevAsync();
        BtnPlay.Click += async (_, _) => await _smtc.TogglePlayPauseAsync();
        BtnNext.Click += async (_, _) => await _smtc.SkipNextAsync();
        BtnLock.Click += (_, _) => SetLocked(true);
        BtnSettings.Click += (_, _) => OpenSettings();
        BtnHide.Click += (_, _) => ToggleShowLyrics();

        LyricView.MouseLeftButtonDown += OnLyricMouseDown;
        LyricView.MouseMove += OnLyricMouseMove;
        LyricView.MouseLeftButtonUp += OnLyricMouseUp;

        LoadOverrides();
        BuildLyricContextMenu();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    // ------------------------------------------------------------------ 生命周期

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var src = (HwndSource?)PresentationSource.FromVisual(this);
        src?.AddHook(WndProc);
        RegisterHotkeys();
    }

    private void RegisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        uint mod = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
        _hkL = Native.RegisterHotKey(_hwnd, 1, mod, (uint)KeyInterop.VirtualKeyFromKey(Key.L));
        _hkH = Native.RegisterHotKey(_hwnd, 2, mod, (uint)KeyInterop.VirtualKeyFromKey(Key.H));
        _hkP = Native.RegisterHotKey(_hwnd, 3, mod, (uint)KeyInterop.VirtualKeyFromKey(Key.P));
        Log.Info($"热键注册: Ctrl+Alt+L={_hkL} Ctrl+Alt+H={_hkH} Ctrl+Alt+P={_hkP}");
    }

    public string GetHotkeySummary()
    {
        string F(bool ok, string name) => ok ? name + " ✓" : name + " ✗ 被其他程序占用";
        return $"{F(_hkL, "Ctrl+Alt+L 锁定/解锁")}    {F(_hkH, "Ctrl+Alt+H 显隐")}    {F(_hkP, "Ctrl+Alt+P 播放/暂停")}";
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case 1: ToggleLock(); handled = true; break;
                case 2: ToggleShowLyrics(); handled = true; break;
                case 3: _ = _smtc.TogglePlayPauseAsync(); handled = true; break;
            }
        }
        return IntPtr.Zero;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyLockState();
        ApplyAppearance();
        _lastPlayingTick = Environment.TickCount64;
        _tick.Start();
        _smtc.Start();
        if (S.DemoMode) _demoClock.Restart();
        else ShowIdleHint("顶栏歌词已就绪 · 播放音乐即显示歌词", 5200);
        Log.Info("主窗口就绪 hwnd=0x" + _hwnd.ToInt64().ToString("X"));
    }

    public void ShutdownCleanup()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        try { _debounce.Stop(); } catch { }
        try { _tick.Stop(); } catch { }
        try { _smtc.Stop(); } catch { }
        try { _loadCts?.Cancel(); } catch { }
        if (_hwnd != IntPtr.Zero)
        {
            Native.UnregisterHotKey(_hwnd, 1);
            Native.UnregisterHotKey(_hwnd, 2);
            Native.UnregisterHotKey(_hwnd, 3);
        }
    }

    public void ExitApp()
    {
        try { _loadCts?.Cancel(); } catch { }
        try { _tick.Stop(); _smtc.Stop(); } catch { }
        try { _settings.Save(); } catch { }
        Application.Current.Shutdown();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                ApplyScreenBounds();
                if (_pillShown) PositionPill();
                _settingsWindow?.SyncFromSettings();
            }
            catch (Exception ex) { Log.Warn("显示器变更处理失败: " + ex.Message); }
        });
    }

    private void ShowIdleHint(string text, int ms)
    {
        _hintText = text;
        _hintUntil = Environment.TickCount64 + ms;
    }

    // ------------------------------------------------------------------ 设置应用

    private void ApplyLockState()
    {
        if (_hwnd == IntPtr.Zero) return;
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW;
        ex = S.Locked ? (ex | Native.WS_EX_TRANSPARENT) : (ex & ~Native.WS_EX_TRANSPARENT);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }

    private void ApplyAppearance()
    {
        var s = S;
        var color = ParseColor(s.TextColor, Colors.White);
        string style = s.BackdropOpacity > 0.004 ? (s.BackdropStyle == "pill" ? "pill" : "bar") : "none";
        LyricView.Configure(s.FontFamily, s.FontSize, s.FontWeight, color, s.StrokeThickness, s.ShowNoteIcon,
            s.PositionX, style, s.BackdropOpacity);

        Backdrop.Opacity = style == "bar" ? Math.Clamp(s.BackdropOpacity, 0, 0.9) : 0;
        Backdrop.Visibility = style == "bar" ? Visibility.Visible : Visibility.Collapsed;

        ApplyScreenBounds();
        LyricView.Cursor = s.Locked ? null : Cursors.SizeAll;

        if (!s.Locked) _forcePillUntil = Environment.TickCount64 + 2600;
        if (s.Locked && _pillShown)
        {
            _pillShown = false;
            ControlPill.Visibility = Visibility.Collapsed;
            Height = StripH;
        }
        if (_pillShown) PositionPill();
    }

    private (WinForms.Screen screen, double scale) ResolveScreen()
    {
        WinForms.Screen? sc = null;
        try
        {
            var screens = WinForms.Screen.AllScreens;
            if (!string.IsNullOrWhiteSpace(S.ScreenDevice))
                sc = screens.FirstOrDefault(x => string.Equals(x.DeviceName, S.ScreenDevice, StringComparison.OrdinalIgnoreCase));
            sc ??= WinForms.Screen.PrimaryScreen ?? (screens.Length > 0 ? screens[0] : null);
        }
        catch { }
        if (sc == null) return (WinForms.Screen.PrimaryScreen!, 1.0);

        double scale = 1.0;
        try
        {
            var b = sc.Bounds;
            var hmon = Native.MonitorFromPoint(new Native.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 }, 2);
            if (hmon != IntPtr.Zero && Native.GetDpiForMonitor(hmon, 0, out uint dx, out _) == 0 && dx > 0)
                scale = dx / 96.0;
        }
        catch { }
        return (sc, scale);
    }

    private void ApplyScreenBounds()
    {
        var (sc, scale) = ResolveScreen();
        if (scale <= 0.1) scale = 1;
        var b = sc.Bounds;
        Width = Math.Max(240, b.Width / scale);
        Left = b.Left / scale;
        Top = b.Top / scale + Math.Clamp(S.TopOffset, 0, 80);
    }

    public List<(string device, string label)> GetScreenChoices()
    {
        var list = new List<(string, string)>();
        try
        {
            foreach (var sc in WinForms.Screen.AllScreens)
            {
                var label = $"{(sc.Primary ? "主显示器" : "副显示器")} {sc.Bounds.Width}×{sc.Bounds.Height}";
                list.Add((sc.DeviceName, label));
            }
        }
        catch { }
        return list;
    }

    /// <summary>悬停胶囊跟随歌词位置（居中在歌词块下方，并限制在屏幕内）。</summary>
    private void PositionPill()
    {
        double w = Width;
        if (w < 1) return;
        double center = 16 + Math.Max(1, w - 32) * Math.Clamp(S.PositionX, 0, 1);
        ControlPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // DesiredSize 含 Margin，这里要的是胶囊本身宽度，避免把旧 Margin 算进去导致偏移
        double marg = ControlPill.Margin.Left + ControlPill.Margin.Right;
        double pw = ControlPill.DesiredSize.Width - marg;
        if (pw < 10 || double.IsNaN(pw)) pw = 236;
        double left = Math.Clamp(center - pw / 2, 8, Math.Max(8, w - pw - 8));
        var m = ControlPill.Margin;
        if (double.IsNaN(m.Left) || Math.Abs(m.Left - left) > 0.5 || Math.Abs(m.Top - (StripH + 4)) > 0.5)
            ControlPill.Margin = new Thickness(left, StripH + 4, 0, 0);
    }

    // ------------------------------------------------------------------ 解锁后拖动歌词条（横向 + 距顶部 0~80）

    private void OnLyricMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (S.Locked) return;
        _dragging = true;
        var p = e.GetPosition(LyricView);
        _dragGrabDx = p.X - LyricView.VisualCenterX;
        _dragStartTop = Top;
        _dragStartScreenY = PointToScreen(e.GetPosition(this)).Y;
        LyricView.CaptureMouse();
        _forcePillUntil = Environment.TickCount64 + 60000;
        e.Handled = true;
    }

    private void OnLyricMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }

        var p = e.GetPosition(LyricView);
        double avail = Math.Max(1, LyricView.ActualWidth - 32);
        double newCenter = p.X - _dragGrabDx;
        double posX = Math.Clamp((newCenter - 16) / avail, 0, 1);
        double screenY = PointToScreen(e.GetPosition(this)).Y;
        double newTop = Math.Clamp(_dragStartTop + (screenY - _dragStartScreenY), 0, 80);

        if (Math.Abs(posX - S.PositionX) > 0.0005 || Math.Abs(newTop - S.TopOffset) > 0.5)
        {
            S.PositionX = Math.Round(posX, 3);
            S.TopOffset = Math.Round(newTop);
            ApplyAppearance();
            _settings.Save();
        }
    }

    private void OnLyricMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        LyricView.ReleaseMouseCapture();
        _forcePillUntil = Environment.TickCount64;
        CommitSettings();
    }

    // ------------------------------------------------------------------ 解锁后的右键菜单

    private void BuildLyricContextMenu()
    {
        var menu = new ContextMenu();
        var miSettings = new MenuItem { Header = "设置…" };
        miSettings.Click += (_, _) => OpenSettings();
        var miSearch = new MenuItem { Header = "搜索 / 更换歌词…" };
        miSearch.Click += (_, _) => OpenLyricSearch();
        var miLock = new MenuItem { Header = "锁定（点击穿透）" };
        miLock.Click += (_, _) => SetLocked(true);
        var miDelayMinus = new MenuItem { Header = "歌词延迟 -0.5 秒" };
        miDelayMinus.Click += (_, _) => AdjustOffset(-500);
        var miDelayPlus = new MenuItem { Header = "歌词延迟 +0.5 秒" };
        miDelayPlus.Click += (_, _) => AdjustOffset(500);
        var miDelayReset = new MenuItem { Header = "歌词延迟归零" };
        miDelayReset.Click += (_, _) => ResetOffset();
        var miDemo = new MenuItem { Header = "演示预览", IsCheckable = true };
        miDemo.Click += (_, _) => ToggleDemo();
        var miHide = new MenuItem { Header = "隐藏歌词（Ctrl+Alt+H 恢复）" };
        miHide.Click += (_, _) => ToggleShowLyrics();
        var miExit = new MenuItem { Header = "退出" };
        miExit.Click += (_, _) => ExitApp();

        menu.Items.Add(miSettings);
        menu.Items.Add(miSearch);
        menu.Items.Add(new Separator());
        menu.Items.Add(miLock);
        menu.Items.Add(new Separator());
        menu.Items.Add(miDelayMinus);
        menu.Items.Add(miDelayPlus);
        menu.Items.Add(miDelayReset);
        menu.Items.Add(new Separator());
        menu.Items.Add(miDemo);
        menu.Items.Add(miHide);
        menu.Items.Add(new Separator());
        menu.Items.Add(miExit);
        menu.Opened += (_, _) =>
        {
            miLock.IsEnabled = !S.Locked;
            miDemo.IsChecked = S.DemoMode;
            miDelayReset.Header = $"歌词延迟归零（当前 {GetOffsetInfo().offset:+0;-0;0} ms）";
        };
        LyricView.ContextMenu = menu;
    }

    /// <summary>设置变化后统一入口：应用到窗口 + 落盘。</summary>
    public void CommitSettings(bool syncWindow = true)
    {
        ApplyLockState();
        ApplyAppearance();
        _settings.Save();
        if (syncWindow) _settingsWindow?.SyncFromSettings();
    }

    public static Color ParseColor(string? text, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(text) && text.StartsWith('#'))
                return (Color)ColorConverter.ConvertFromString(text)!;
        }
        catch { }
        return fallback;
    }

    // ------------------------------------------------------------------ 对外操作（托盘 / 设置窗口 / 热键）

    public void ToggleLock() => SetLocked(!S.Locked);

    public void SetLocked(bool locked)
    {
        S.Locked = locked;
        if (!locked) _forcePillUntil = Environment.TickCount64 + 2600;
        CommitSettings();
    }

    public void ToggleShowLyrics()
    {
        S.ShowLyrics = !S.ShowLyrics;
        if (S.ShowLyrics && !_smtc.Snapshot.HasSession)
            ShowIdleHint("歌词已显示 · 播放音乐即出现", 2600);
        CommitSettings();
    }

    public void ToggleDemo() => SetDemo(!S.DemoMode);

    public void SetDemo(bool on)
    {
        S.DemoMode = on;
        if (on)
        {
            try { _loadCts?.Cancel(); } catch { }
            _debounce.Stop();
            _pendingSongKey = "";
            _loading = false;
            _nonMusic = false;
            _doc = null;
            _docSongKey = "";
            _demoClock.Restart();
        }
        else
        {
            _demoClock.Reset();
            var snap = _smtc.Snapshot;
            if (snap.HasSession) _ = StartLyricLoadAsync(snap);
            else { _doc = null; _docSongKey = ""; }
        }
        CommitSettings();
    }

    // ---------------- 歌词延迟：当前歌曲单独记忆 / 全局默认 ----------------

    public (int offset, bool perSong, string songLabel) GetOffsetInfo()
    {
        var snap = _smtc.Snapshot;
        if (!S.DemoMode && snap.HasSession)
        {
            var label = string.IsNullOrWhiteSpace(snap.Title) ? "当前歌曲" : snap.Title!;
            if (S.SongOffsets.TryGetValue(snap.SongKey, out var v)) return (v, true, label);
            return (S.LyricOffsetMs, false, label);
        }
        return (S.LyricOffsetMs, false, "");
    }

    /// <summary>由设置窗口调用：写入当前歌曲的单独延迟（或全局默认），不负责保存。</summary>
    public void SetOffsetValue(int ms)
    {
        ms = Math.Clamp(ms, -5000, 5000);
        var snap = _smtc.Snapshot;
        if (!S.DemoMode && snap.HasSession && !string.IsNullOrWhiteSpace(snap.Title))
            S.SongOffsets[snap.SongKey] = ms;
        else
            S.LyricOffsetMs = ms;
    }

    private int EffectiveOffset()
    {
        var snap = _smtc.Snapshot;
        if (!S.DemoMode && snap.HasSession && S.SongOffsets.TryGetValue(snap.SongKey, out var v)) return v;
        return S.LyricOffsetMs;
    }

    public void AdjustOffset(int deltaMs)
    {
        SetOffsetValue(GetOffsetInfo().offset + deltaMs);
        CommitSettings();
    }

    public void ResetOffset()
    {
        var snap = _smtc.Snapshot;
        if (!S.DemoMode && snap.HasSession) S.SongOffsets.Remove(snap.SongKey);
        S.LyricOffsetMs = 0;
        CommitSettings();
    }

    // ---------------- 手动更换歌词 ----------------

    public void ReMatch()
    {
        var snap = _smtc.Snapshot;
        if (!snap.HasSession || S.DemoMode) return;
        if (_overrides.Remove(snap.SongKey)) SaveOverrides();
        _ = StartLyricLoadAsync(snap, force: true);
    }

    public string GetSearchQuery()
    {
        var snap = _smtc.Snapshot;
        if (!snap.HasSession) return "";
        return string.IsNullOrWhiteSpace(snap.Artist) ? snap.Title ?? "" : $"{snap.Title} {snap.Artist}";
    }

    public bool HasCurrentSong => _smtc.Snapshot.HasSession && !S.DemoMode;

    public bool HasManualOverride()
    {
        var snap = _smtc.Snapshot;
        return snap.HasSession && _overrides.ContainsKey(snap.SongKey);
    }

    public Task<List<LyricHit>> SearchLyricsAsync(string query, CancellationToken ct) => _lyrics.SearchAsync(query, ct);

    public async Task<bool> ApplyManualLyricAsync(LyricHit hit, CancellationToken ct)
    {
        var snap = _smtc.Snapshot;
        if (!snap.HasSession) return false;
        var doc = await _lyrics.ResolveHitAsync(hit, ct);
        if (doc == null) return false;
        if (!doc.Source.Contains("手动")) doc.Source += "·手动";
        _overrides[snap.SongKey] = doc;
        SaveOverrides();

        try { _loadCts?.Cancel(); } catch { }
        _debounce.Stop();
        _pendingSongKey = "";
        _loading = false;
        _nonMusic = false;
        _doc = doc;
        _docSongKey = snap.SongKey;
        Log.Info($"手动选定歌词: [{doc.Source}] {doc.MatchedTitle} - {doc.MatchedArtist} lines={doc.Lines.Count}");
        return true;
    }

    public void ClearManualOverride()
    {
        var snap = _smtc.Snapshot;
        if (!snap.HasSession) return;
        if (_overrides.Remove(snap.SongKey)) SaveOverrides();
        _ = StartLyricLoadAsync(snap);
    }

    private void LoadOverrides()
    {
        try
        {
            if (File.Exists(OverridesFile))
                _overrides = JsonSerializer.Deserialize<Dictionary<string, LyricDocument>>(File.ReadAllText(OverridesFile))
                             ?? new Dictionary<string, LyricDocument>();
        }
        catch (Exception ex)
        {
            Log.Warn("读取手动歌词失败: " + ex.Message);
            _overrides = new Dictionary<string, LyricDocument>();
        }
    }

    private void SaveOverrides()
    {
        try { File.WriteAllText(OverridesFile, JsonSerializer.Serialize(_overrides)); }
        catch (Exception ex) { Log.Warn("保存手动歌词失败: " + ex.Message); }
    }

    public void OpenLyricSearch()
    {
        if (_searchWindow is { IsLoaded: true })
        {
            _searchWindow.Activate();
            return;
        }
        _searchWindow = new LyricSearchWindow(this);
        if (_settingsWindow is { IsLoaded: true }) _searchWindow.Owner = _settingsWindow;
        _searchWindow.Closed += (_, _) => _searchWindow = null;
        _searchWindow.ShowDialog();
    }

    public int ClearLyricCache() => _lyrics.ClearCache();

    public (int count, long bytes) GetLyricCacheStats() => _lyrics.GetCacheStats();

    public void OpenSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(this, _settings);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.SyncFromSettings();
    }

    public string DescribeNowPlaying()
    {
        if (S.DemoMode) return "演示预览（虚构歌词）";
        var snap = _smtc.Snapshot;
        if (!snap.HasSession) return "未检测到正在播放的音乐";
        var title = string.IsNullOrWhiteSpace(snap.Title) ? "未知歌曲" : snap.Title;
        var artist = string.IsNullOrWhiteSpace(snap.Artist) ? "" : " - " + snap.Artist;
        var state = snap.IsPlaying ? "" : "（已暂停）";
        return title + artist + state;
    }

    public string DescribeLyricStatus()
    {
        if (S.DemoMode) return "当前：演示预览（虚构歌词，不联网）";
        var snap = _smtc.Snapshot;
        if (!snap.HasSession)
            return "当前：未检测到正在播放的音乐（QQ音乐、网易云、酷狗、Spotify、浏览器网页播放等大多支持系统媒体会话）";
        var title = string.IsNullOrWhiteSpace(snap.Title) ? "未知歌曲" : snap.Title;
        var artist = string.IsNullOrWhiteSpace(snap.Artist) ? "" : " - " + snap.Artist;
        if (_nonMusic) return $"当前：{title}{artist} · 非歌曲内容（广告 / 视频 / 短音频），已静默隐藏不显示";
        if (_loading) return $"当前：{title}{artist} · 正在匹配歌词…";
        if (_doc == null) return $"当前：{title}{artist} · 暂无歌词（可点「搜索 / 更换歌词」手动选一版）";
        if (_doc.Instrumental) return $"当前：{title}{artist} · 纯音乐（{_doc.Source}）";
        var manual = _overrides.ContainsKey(snap.SongKey) ? "手动指定 · " : "";
        var trans = _doc.HasTranslation ? " · 含翻译" : "";
        return $"当前：{title}{artist} · {_doc.Lines.Count} 行歌词 · {manual}来源 {_doc.Source}（匹配到：{_doc.MatchedTitle} - {_doc.MatchedArtist}）{trans}";
    }

    // ------------------------------------------------------------------ SMTC → 歌词（含防抖）

    private void OnSmtcChanged()
    {
        if (S.DemoMode) return;
        var snap = _smtc.Snapshot;
        if (snap.IsPlaying) _lastPlayingTick = Environment.TickCount64;

        if (!snap.HasSession || string.IsNullOrWhiteSpace(snap.Title))
        {
            _debounce.Stop();
            _pendingSongKey = "";
            ClearLoadedLyric();
            return;
        }

        var key = snap.SongKey;
        if (key == _docSongKey && !_loading)
        {
            _pendingSongKey = "";
            _debounce.Stop();
            return;
        }
        if (key == _pendingSongKey && (_debounce.IsEnabled || _loading)) return;

        // 网页播放器常常先报页面标题（如「Spotify – 已按讚的歌曲」）再报真实歌名：等 550ms 稳定后再加载
        _pendingSongKey = key;
        _debounce.Stop();
        _debounce.Start();
    }

    private async void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounce.Stop();
        var snap = _smtc.Snapshot;
        if (S.DemoMode || !snap.HasSession || string.IsNullOrWhiteSpace(snap.Title)) return;
        if (snap.SongKey == _docSongKey && !_loading) return;
        _pendingSongKey = "";
        await StartLyricLoadAsync(snap);
    }

    private void ClearLoadedLyric()
    {
        try { _loadCts?.Cancel(); } catch { }
        _loading = false;
        _nonMusic = false;
        _doc = null;
        _docSongKey = "";
    }

    /// <summary>广告、短视频、B 站/本地视频播放器、超长视频标题：不搜歌词、不显示。</summary>
    private static bool IsNonMusicContent(SmtcSnapshot snap)
    {
        var title = (snap.Title ?? "").Trim();
        if (title.Length == 0) return true;
        if (snap.DurationMs > 0 && snap.DurationMs < 45_000) return true;                 // 广告 / 短视频
        if (title.Contains("_BiliBox", StringComparison.OrdinalIgnoreCase)) return true;    // 本地播放器视频
        if (title is "廣告" or "广告" or "Advertisement" or "Advertisement.") return true;
        if (title.Length >= 46) return true;                                               // 超长标题基本是视频
        return false;
    }

    private async Task StartLyricLoadAsync(SmtcSnapshot snap, bool force = false)
    {
        _debounce.Stop();
        _pendingSongKey = "";
        try { _loadCts?.Cancel(); } catch { }
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        var key = snap.SongKey;

        _loading = true;
        _loadStartedTick = Environment.TickCount64;
        _nonMusic = false;
        Log.Info($"切歌: {snap.Title} - {snap.Artist} dur={snap.DurationMs}ms app={snap.AppId}");

        if (IsNonMusicContent(snap))
        {
            _loading = false;
            _nonMusic = true;
            _doc = null;
            _docSongKey = key;
            Log.Info("非歌曲内容（广告 / 视频 / 短音频），不搜索歌词、不显示");
            return;
        }

        try
        {
            LyricDocument? doc;
            if (!force && _overrides.TryGetValue(key, out var ov))
            {
                doc = ov;
                if (!doc.Source.Contains("手动")) doc.Source += "·手动";
                Log.Info($"使用手动指定歌词: {doc.MatchedTitle} - {doc.MatchedArtist}");
            }
            else
            {
                doc = await _lyrics.GetLyricsAsync(snap.Title, snap.Artist, snap.DurationMs, ct, force);
            }

            if (ct.IsCancellationRequested || S.DemoMode) return;
            var cur = _smtc.Snapshot;
            if (!cur.HasSession || cur.SongKey != key) return;

            _doc = doc;
            _docSongKey = key;
            _loading = false;

            if (doc != null)
            {
                Log.Info($"歌词就绪: [{doc.Source}] {doc.MatchedTitle} - {doc.MatchedArtist} lines={doc.Lines.Count} trans={doc.HasTranslation}");
                if (S.TranslationEnabled && doc.HasTimedLines && !doc.HasTranslation)
                    _ = EnrichTranslationAsync(doc, snap, ct);
            }
            else
            {
                Log.Info("没有可用歌词");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("歌词加载失败", ex);
            if (!ct.IsCancellationRequested) { _loading = false; _doc = null; _docSongKey = key; }
        }
    }

    /// <summary>LRCLIB 命中的外语歌没有翻译：后台去网易云补一份 tlyric 挂到当前文档上。</summary>
    private async Task EnrichTranslationAsync(LyricDocument doc, SmtcSnapshot snap, CancellationToken ct)
    {
        try
        {
            bool ok = await _lyrics.TryEnrichTranslationAsync(doc, snap.Title, snap.Artist, snap.DurationMs, ct);
            if (!ok || ct.IsCancellationRequested) return;
            if (!ReferenceEquals(doc, _doc)) return;
            _lyrics.SaveCache(snap.Title, snap.Artist, doc);
            Log.Info("已补充翻译");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("翻译补充异常: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ 100ms 主循环

    private void OnTick()
    {
        long now = Environment.TickCount64;
        var s = S;
        var snap = _smtc.Snapshot;

        double pos;
        bool playing, hasSession;
        if (s.DemoMode)
        {
            if (!_demoClock.IsRunning) _demoClock.Start();
            pos = _demoClock.Elapsed.TotalMilliseconds % DemoTotalMs;
            playing = true;
            hasSession = true;
        }
        else
        {
            pos = _smtc.GetPositionMs();
            playing = snap.IsPlaying;
            hasSession = snap.HasSession;
            if (playing) _lastPlayingTick = now;
        }

        // 当前歌词文本
        var text = ComputeText(pos, hasSession);
        if (text != _displayText)
        {
            _displayText = text;
            LyricView.SetText(text);
        }
        LyricView.SetNoteActive(playing);

        // 解锁后：鼠标悬停 / 刚解锁 2.6 秒内 显示胶囊工具条
        bool pill = !s.Locked && (Root.IsMouseOver || now < _forcePillUntil);
        if (pill != _pillShown)
        {
            _pillShown = pill;
            ControlPill.Visibility = pill ? Visibility.Visible : Visibility.Collapsed;
            Height = StripH + (pill ? 50 : 0);
        }
        if (pill)
        {
            UpdatePillControls(playing);
            PositionPill();
        }

        // 显隐（淡入淡出）
        bool visible = ComputeVisible(now, playing, hasSession, s);
        AnimateOpacity(visible ? 1 : 0);

        // 低功耗：完全隐藏时主循环降频到 500ms
        long interval = (visible || _pillShown) ? 100 : 500;
        if ((long)_tick.Interval.TotalMilliseconds != interval)
            _tick.Interval = TimeSpan.FromMilliseconds(interval);

        // 隐藏超过 4 秒：回收一次内存（工作集）
        if (!visible)
        {
            if (_hiddenSince == 0) _hiddenSince = now;
            else if (now - _hiddenSince > 4000 && !_trimmed)
            {
                _trimmed = true;
                try
                {
                    GC.Collect(2, GCCollectionMode.Optimized, true, true);
                    Native.EmptyWorkingSet(Native.GetCurrentProcess());
                }
                catch { }
            }
        }
        else
        {
            _hiddenSince = 0;
            _trimmed = false;
        }

        // 维持置顶
        if (visible && now - _lastTopmostTick > 1800)
        {
            _lastTopmostTick = now;
            EnsureTopmost();
        }
    }

    private void UpdatePillControls(bool playing)
    {
        var glyph = playing ? "\uE769" : "\uE768";
        if (_playGlyph != glyph)
        {
            _playGlyph = glyph;
            BtnPlay.Content = glyph;
        }

        var snap = _smtc.Snapshot;
        bool has = snap.HasSession && !S.DemoMode;
        bool canPrev = has && snap.CanPrev;
        bool canNext = has && snap.CanNext;
        bool canPlay = has && snap.CanToggle;
        if (BtnPrev.IsEnabled != canPrev) BtnPrev.IsEnabled = canPrev;
        if (BtnNext.IsEnabled != canNext) BtnNext.IsEnabled = canNext;
        if (BtnPlay.IsEnabled != canPlay) BtnPlay.IsEnabled = canPlay;
    }

    private string ComputeText(double pos, bool hasSession)
    {
        var s = S;
        long now = Environment.TickCount64;

        if (s.DemoMode)
        {
            int idx = -1;
            for (int i = 0; i < DemoLines.Length; i++)
                if (DemoLines[i].Ms <= pos) idx = i;
            return idx < 0 ? "···" : DemoLines[idx].Text;
        }

        if (!hasSession)
        {
            if (now < _hintUntil && _hintText.Length > 0) return _hintText;
            return s.AutoHideWhenIdle ? "" : "等待音乐播放…";
        }

        if (_nonMusic) return "";
        if (_doc != null)
        {
            if (_doc.Instrumental) return "纯音乐，请欣赏";
            var lines = _doc.Lines;
            if (lines.Count == 0) return "暂无歌词";

            double t = pos + EffectiveOffset();
            int lo = 0, hi = lines.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (lines[mid].TimeMs <= t) { ans = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (ans < 0) return "···";
            var line = lines[ans];
            if (s.TranslationEnabled && !string.IsNullOrWhiteSpace(line.Translation) && t - line.TimeMs >= 2200)
                return line.Translation!;
            return line.Text;
        }

        if (_loading) return now - _loadStartedTick > 500 ? "正在匹配歌词…" : "···";
        return "暂无歌词";
    }

    private bool ComputeVisible(long now, bool playing, bool hasSession, AppSettings s)
    {
        if (!s.ShowLyrics) return false;
        if (s.DemoMode) return true;
        if (s.HideInFullscreen && IsFullscreenForeground()) return false;
        if (hasSession)
        {
            if (_nonMusic) return false;                 // 广告 / 视频 → 静默隐藏
            if (playing) return true;
            if (!s.AutoHideWhenIdle) return true;
            return now - _lastPlayingTick < 8000;        // 暂停后保留 8 秒再淡出
        }
        if (!s.AutoHideWhenIdle) return true;
        return now < _hintUntil;                         // 空状态提示期间短暂显示
    }

    private void AnimateOpacity(double to)
    {
        if (Math.Abs(_opacityTarget - to) < 0.001) return;
        _opacityTarget = to;
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0.5 ? 180 : 320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Root.BeginAnimation(OpacityProperty, anim);
    }

    private void EnsureTopmost()
    {
        if (_hwnd != IntPtr.Zero)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private bool IsFullscreenForeground()
    {
        long now = Environment.TickCount64;
        if (now - _lastFullscreenProbe < 300) return _lastFullscreen;
        _lastFullscreenProbe = now;

        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd) return _lastFullscreen = false;

        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return _lastFullscreen = false;

        var sb = new System.Text.StringBuilder(64);
        Native.GetClassName(fg, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return _lastFullscreen = false;

        if (!Native.GetWindowRect(fg, out var r)) return _lastFullscreen = false;
        var mon = Native.MonitorFromWindow(fg, 2);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return _lastFullscreen = false;
        var m = mi.rcMonitor;
        bool full = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        return _lastFullscreen = full;
    }
}
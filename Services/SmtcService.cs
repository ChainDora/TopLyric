using System;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;

namespace TopLyric.Services;

public sealed record SmtcSnapshot(
    bool HasSession, string AppId, string Title, string Artist, string Album,
    long DurationMs, bool IsPlaying, bool CanToggle, bool CanNext, bool CanPrev)
{
    public static readonly SmtcSnapshot Empty = new(false, "", "", "", "", 0, false, false, false, false);
    public string SongKey => HasSession ? Title.Trim() + "|" + Artist.Trim() : "";
}

/// <summary>
/// 读取 Windows 系统媒体会话（SMTC）：正在播放的歌名 / 歌手 / 播放状态 / 进度。
/// 所有状态与事件都在 UI 线程（创建时的 Dispatcher）上处理。
/// </summary>
public sealed class SmtcService
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;

    private long _anchorPosMs;
    private long _anchorTick;
    private bool _playing;
    private long _durationMs;
    private string _title = "", _artist = "", _album = "", _appId = "";
    private bool _hasSession, _canToggle, _canNext, _canPrev;
    private long _lastMetaTick;
    private bool _polling;

    public SmtcSnapshot Snapshot { get; private set; } = SmtcSnapshot.Empty;
    public event Action? Changed;

    public SmtcService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public void Start()
    {
        _timer.Start();
        _ = PollAsync();
    }

    public void Stop() => _timer.Stop();

    /// <summary>当前播放位置（毫秒）：锚点位置 + 播放中经过的单调时钟时间。</summary>
    public double GetPositionMs()
    {
        long p = _anchorPosMs + (_playing ? Environment.TickCount64 - _anchorTick : 0);
        if (_durationMs > 0) p = Math.Clamp(p, 0, _durationMs);
        return Math.Max(0, p);
    }

    private void Anchor(long posMs)
    {
        _anchorPosMs = Math.Max(0, posMs);
        _anchorTick = Environment.TickCount64;
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            if (_manager == null)
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_manager != null) Log.Info("SMTC 管理器已连接");
                else Log.Warn("SMTC 管理器为空");
            }
            if (_manager == null) return;

            GlobalSystemMediaTransportControlsSession? pick = null;
            try
            {
                foreach (var s in _manager.GetSessions())
                {
                    try
                    {
                        if (s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            pick = s;
                            break;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            pick ??= _manager.GetCurrentSession();

            if (!ReferenceEquals(pick, _session))
            {
                Detach(_session);
                _session = pick;
                Attach(_session);
                _lastMetaTick = 0;
                Log.Info(pick == null ? "SMTC: 无会话" : "SMTC: 会话切换 → " + SafeAppId(pick));
            }
            if (_session == null)
            {
                if (_hasSession) ClearState();
                return;
            }
            await RefreshAsync(false);
        }
        catch (Exception ex)
        {
            Log.Error("SMTC 轮询异常", ex);
        }
        finally
        {
            _polling = false;
        }
    }

    private static string SafeAppId(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.SourceAppUserModelId ?? "?"; } catch { return "?"; }
    }

    private void Attach(GlobalSystemMediaTransportControlsSession? s)
    {
        if (s == null) return;
        try
        {
            s.MediaPropertiesChanged += OnMediaPropsChanged;
            s.PlaybackInfoChanged += OnPlaybackInfoChanged;
            s.TimelinePropertiesChanged += OnTimelineChanged;
        }
        catch (Exception ex) { Log.Warn("挂接 SMTC 事件失败: " + ex.Message); }
    }

    private void Detach(GlobalSystemMediaTransportControlsSession? s)
    {
        if (s == null) return;
        try
        {
            s.MediaPropertiesChanged -= OnMediaPropsChanged;
            s.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            s.TimelinePropertiesChanged -= OnTimelineChanged;
        }
        catch { }
    }

    private void OnMediaPropsChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => _dispatcher.BeginInvoke(() => _ = RefreshAsync(true));

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => _dispatcher.BeginInvoke(() => _ = RefreshAsync(false));

    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => _dispatcher.BeginInvoke(() => _ = RefreshAsync(false));

    private async Task RefreshAsync(bool forceMeta)
    {
        if (_session == null) return;
        try
        {
            var s = _session;
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? info = null;
            try { info = s.GetPlaybackInfo(); } catch { }

            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var c = info?.Controls;
            _canToggle = c == null || c.IsPlayEnabled || c.IsPauseEnabled;
            _canNext = c?.IsNextEnabled == true;
            _canPrev = c?.IsPreviousEnabled == true;

            long dur = _durationMs;
            try
            {
                var tp = s.GetTimelineProperties();
                long pos = (long)tp.Position.TotalMilliseconds;
                if (tp.EndTime > tp.StartTime) dur = (long)(tp.EndTime - tp.StartTime).TotalMilliseconds;
                if (playing)
                {
                    var lu = tp.LastUpdatedTime;
                    if (lu > new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero))
                    {
                        var delta = (DateTimeOffset.Now - lu).TotalMilliseconds;
                        if (delta > 0 && delta < 6 * 3600_000) pos += (long)delta;
                    }
                }
                pos = dur > 0 ? Math.Clamp(pos, 0, dur) : Math.Max(0, pos);
                _durationMs = dur;
                Anchor(pos);
            }
            catch { }

            bool metaStale = forceMeta || _title.Length == 0 || Environment.TickCount64 - _lastMetaTick > 2500;
            if (metaStale)
            {
                _lastMetaTick = Environment.TickCount64;
                try
                {
                    var mp = await s.TryGetMediaPropertiesAsync();
                    if (mp != null)
                    {
                        _title = mp.Title ?? "";
                        _artist = mp.Artist ?? "";
                        _album = mp.AlbumTitle ?? "";
                    }
                }
                catch { }
            }

            _playing = playing;
            _appId = SafeAppId(s);
            _hasSession = true;

            var snap = new SmtcSnapshot(true, _appId, _title, _artist, _album, _durationMs, _playing, _canToggle, _canNext, _canPrev);
            bool changed = snap != Snapshot;
            Snapshot = snap;
            if (changed) Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("SMTC 刷新异常", ex);
        }
    }

    private void ClearState()
    {
        _hasSession = false;
        _playing = false;
        _title = _artist = _album = _appId = "";
        _durationMs = 0;
        Anchor(0);
        Snapshot = SmtcSnapshot.Empty;
        Changed?.Invoke();
    }

    public async Task TogglePlayPauseAsync()
    {
        try
        {
            if (_session != null)
            {
                await _session.TryTogglePlayPauseAsync();
                _ = RefreshAsync(false);
            }
        }
        catch (Exception ex) { Log.Warn("播放/暂停失败: " + ex.Message); }
    }

    public async Task SkipNextAsync()
    {
        try { if (_session != null) await _session.TrySkipNextAsync(); }
        catch (Exception ex) { Log.Warn("下一首失败: " + ex.Message); }
    }

    public async Task SkipPrevAsync()
    {
        try { if (_session != null) await _session.TrySkipPreviousAsync(); }
        catch (Exception ex) { Log.Warn("上一首失败: " + ex.Message); }
    }

    /// <summary>诊断用：列出当前所有 SMTC 会话。</summary>
    public static async Task<string> ProbeAsync()
    {
        var sb = new StringBuilder();
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            sb.AppendLine("manager=" + (mgr != null));
            if (mgr != null)
            {
                var cur = mgr.GetCurrentSession();
                sb.AppendLine("current=" + (cur == null ? "null" : SafeAppId(cur)));
                foreach (var s in mgr.GetSessions())
                {
                    var info = SafeAppId(s);
                    try { info += " | status=" + s.GetPlaybackInfo().PlaybackStatus; } catch { }
                    try
                    {
                        var mp = await s.TryGetMediaPropertiesAsync();
                        info += $" | title={mp.Title} | artist={mp.Artist} | album={mp.AlbumTitle}";
                    }
                    catch { }
                    try
                    {
                        var tp = s.GetTimelineProperties();
                        info += $" | pos={tp.Position} | end={tp.EndTime} | lu={tp.LastUpdatedTime:o}";
                    }
                    catch { }
                    sb.AppendLine("session: " + info);
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("probe error: " + ex);
        }
        return sb.ToString();
    }
}
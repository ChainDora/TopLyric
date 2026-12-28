using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TopLyric.Services;

namespace TopLyric;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIconManager? _tray;
    private MainWindow? _overlay;
    private SettingsManager? _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppPaths.Ensure();
        var args = e.Args ?? Array.Empty<string>();

        // 诊断模式：把当前所有 SMTC 会话写到 probe.txt 后退出
        if (args.Any(a => a.Equals("--probe", StringComparison.OrdinalIgnoreCase)))
        {
            string text;
            try { text = Task.Run(() => SmtcService.ProbeAsync()).GetAwaiter().GetResult(); }
            catch (Exception ex) { text = "probe exception: " + ex; }
            File.WriteAllText(Path.Combine(AppPaths.BaseDir, "probe.txt"), text);
            Shutdown(0);
            return;
        }

        // 自测模式：验证自动匹配 / 翻译补充 / 手动搜索，结果写到 selftest.txt 后退出
        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            string text;
            try { text = Task.Run(SelfTestAsync).GetAwaiter().GetResult(); }
            catch (Exception ex) { text = "selftest exception: " + ex; }
            File.WriteAllText(Path.Combine(AppPaths.BaseDir, "selftest.txt"), text);
            Shutdown(0);
            return;
        }

        _mutex = new Mutex(true, "TopLyric_SingleInstance_v1", out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        _settings = new SettingsManager();
        _settings.Load();
        if (args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase)))
            _settings.Current.DemoMode = true;

        _overlay = new MainWindow(_settings);
        MainWindow = _overlay;
        _overlay.Show();
        _tray = new TrayIconManager(_overlay);

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("未处理异常", ex.Exception);
            try
            {
                System.Windows.MessageBox.Show("顶栏歌词遇到一个错误，已写入日志：\n" + ex.Exception.Message,
                    "顶栏歌词", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
            ex.Handled = true;
        };

        if (args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
            _overlay.OpenSettings();
        if (args.Any(a => a.Equals("--search", StringComparison.OrdinalIgnoreCase)))
            _overlay.OpenLyricSearch();

        if (!_settings.Current.FirstRunDone && !_settings.Current.DemoMode)
        {
            _settings.Current.FirstRunDone = true;
            _settings.Save();
            _tray.ShowBalloon();
        }
    }

    private static async Task<string> SelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        var svc = new LyricService();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = cts.Token;

        // 1) 英文歌自动匹配 + 翻译补充
        var doc = await svc.GetLyricsAsync("Cry", "Cigarettes After Sex", 256000, ct, force: true);
        sb.AppendLine("auto: " + (doc == null ? "null" : $"{doc.Source} | {doc.MatchedTitle} | lines={doc.Lines.Count} | trans={doc.HasTranslation}"));
        if (doc != null)
        {
            bool ok = await svc.TryEnrichTranslationAsync(doc, "Cry", "Cigarettes After Sex", 256000, ct);
            sb.AppendLine($"enrich: ok={ok} trans={doc.HasTranslation}");
            var l = doc.Lines.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Translation));
            if (l != null) sb.AppendLine($"sample: [{l.TimeMs}] {l.Text} => {l.Translation}");
            svc.SaveCache("Cry", "Cigarettes After Sex", doc);
        }

        // 2) 手动搜索
        var hits = await svc.SearchAsync("晴天 周杰伦", ct);
        sb.AppendLine($"search: {hits.Count} hits");
        foreach (var h in hits.Take(5)) sb.AppendLine($"  - [{h.Source}] {h.Title} / {h.Artist} | {h.DurationText} | synced={h.HasSynced}");
        if (hits.Count > 0)
        {
            var h0 = hits.FirstOrDefault(h => h.HasSynced) ?? hits[0];
            var d2 = await svc.ResolveHitAsync(h0, ct);
            sb.AppendLine("resolve: " + (d2 == null ? "null" : $"{d2.MatchedTitle} lines={d2.Lines.Count}"));
        }
        return sb.ToString();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _tray?.Dispose(); } catch { }
        try { _overlay?.ShutdownCleanup(); } catch { }
        base.OnExit(e);
    }
}
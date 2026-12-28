using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TopLyric.Models;

namespace TopLyric.Services;

/// <summary>歌词候选：用于自动匹配，也用于设置里的「搜索 / 更换歌词」结果列表。</summary>
public sealed class LyricHit
{
    public string Source { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public long DurationMs { get; init; }
    public bool HasSynced { get; init; }
    public bool Instrumental { get; init; }

    internal string? Lrc { get; init; }
    internal string? TLrc { get; init; }
    internal Func<CancellationToken, Task<(string? lrc, string? tlyric)>>? Fetch { get; init; }
    internal double Score { get; set; }

    public string DurationText => DurationMs > 0 ? TimeSpan.FromMilliseconds(DurationMs).ToString(@"m\:ss") : "—";

    public string SubText => $"{(string.IsNullOrWhiteSpace(Artist) ? "未知歌手" : Artist)} · {DurationText} · {Source}" + (Instrumental ? " · 纯音乐" : HasSynced ? " · 有时间轴" : " · 无时间轴");
}

/// <summary>
/// 歌词获取：本地缓存 → 网易云音乐 + LRCLIB 并行搜索 → 打分选最优 → 解析 LRC。
/// 同时支持：手动搜索候选、翻译（网易云 tlyric）补充。
/// </summary>
public sealed class LyricService
{
    private const double AcceptScore = 0.55;
    private readonly HttpClient _http;
    private readonly string _cacheDir = AppPaths.LyricCacheDir;

    public LyricService()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(9) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    }

    private sealed class CacheEnvelope
    {
        public LyricDocument? Doc { get; set; }
        public string QueryTitle { get; set; } = "";
        public string QueryArtist { get; set; } = "";
        public DateTime SavedAt { get; set; }
    }

    // ------------------------------------------------------------------ 自动匹配

    public async Task<LyricDocument?> GetLyricsAsync(string title, string artist, long durationMs, CancellationToken ct, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        title = title.Trim();
        artist = (artist ?? "").Trim();

        var key = CacheKey(title, artist);
        if (!force && TryReadCache(key, out var cached) && cached != null) return cached;

        var q = artist.Length == 0 ? title : $"{title} {artist}";
        var lists = await Task.WhenAll(
            SafeSearch(() => SearchNeteaseAsync(q, ct)),
            SafeSearch(() => SearchLrclibAsync(title, artist, ct))
        ).ConfigureAwait(false);

        var all = lists.SelectMany(x => x).ToList();
        foreach (var c in all)
            c.Score = LyricMath.Score(title, artist, durationMs, c.Title, c.Artist, c.DurationMs, c.Lrc != null);
        var ranked = all.Where(c => c.Score > 0).OrderByDescending(c => c.Score).Take(4).ToList();

        foreach (var c in ranked)
        {
            if (c.Score < AcceptScore) break;
            var doc = await ResolveHitAsync(c, ct).ConfigureAwait(false);
            if (doc == null) continue;
            WriteCache(key, doc, title, artist);
            Log.Info($"歌词命中 [{c.Source}] {c.Title} / {c.Artist} score={c.Score:F2} lines={doc.Lines.Count} instrumental={doc.Instrumental} trans={doc.HasTranslation}");
            return doc;
        }

        Log.Warn($"未找到歌词: {title} - {artist} (候选 {ranked.Count})");
        return null;
    }

    /// <summary>把一个候选解析成歌词文档（必要时拉取详情）。没有可用时间轴歌词时返回 null。</summary>
    public async Task<LyricDocument?> ResolveHitAsync(LyricHit hit, CancellationToken ct)
    {
        string? lrc = hit.Lrc, tlrc = hit.TLrc;
        if (lrc == null && hit.Fetch != null && !hit.Instrumental)
        {
            try
            {
                var r = await hit.Fetch(ct).ConfigureAwait(false);
                lrc = r.lrc;
                tlrc = r.tlyric;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Warn($"拉取歌词失败 [{hit.Source}] {hit.Title}: {ex.Message}");
                return null;
            }
        }

        if (hit.Instrumental && string.IsNullOrWhiteSpace(lrc))
        {
            return new LyricDocument
            {
                Instrumental = true, Source = hit.Source, MatchedTitle = hit.Title, MatchedArtist = hit.Artist,
                MatchedDurationMs = hit.DurationMs, SavedAt = DateTime.Now,
            };
        }
        if (string.IsNullOrWhiteSpace(lrc)) return null;

        var doc = LrcParser.Parse(lrc, hit.Source);
        if (doc.Lines.Count == 0)
        {
            if (!lrc.Contains("纯音乐")) return null;
            doc.Instrumental = true;
        }
        else
        {
            AttachTranslations(doc, tlrc);
        }
        doc.Source = hit.Source;
        doc.MatchedTitle = hit.Title;
        doc.MatchedArtist = hit.Artist;
        doc.MatchedDurationMs = hit.DurationMs;
        doc.SavedAt = DateTime.Now;
        return doc;
    }

    // ------------------------------------------------------------------ 手动搜索

    /// <summary>设置里「搜索 / 更换歌词」用：按关键词搜索可选版本（网易云在前，LRCLIB 在后）。</summary>
    public async Task<List<LyricHit>> SearchAsync(string query, CancellationToken ct)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new List<LyricHit>();
        var lists = await Task.WhenAll(
            SafeSearch(() => SearchNeteaseAsync(query, ct)),
            SafeSearch(() => SearchLrclibByQueryAsync(query, ct))
        ).ConfigureAwait(false);
        var result = new List<LyricHit>();
        result.AddRange(lists[0]);
        result.AddRange(lists[1]);

        // 简单相关性排序：歌名精确命中 + 歌手吻合的排前面（避免翻唱 / 伴奏版盖过原版）
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => LyricMath.NormalizeTitle(t))
            .Where(t => t.Length > 0)
            .Distinct()
            .ToList();
        double Relevance(LyricHit h)
        {
            var tn = LyricMath.NormalizeTitle(h.Title);
            double sc = 0;
            foreach (var tk in tokens)
            {
                if (tn == tk) sc = Math.Max(sc, 3.0);
                else if (tn.Length > 0 && (tn.Contains(tk) || tk.Contains(tn))) sc = Math.Max(sc, 1.2);
                if (LyricMath.ArtistMatch(h.Artist, tk)) sc += 2.0;
            }
            if (h.HasSynced) sc += 0.4;
            if (h.Source == "LRCLIB") sc += 0.05;
            return sc;
        }
        return result.OrderByDescending(Relevance).ToList();
    }

    // ------------------------------------------------------------------ 翻译

    /// <summary>
    /// 给已匹配的歌词补充中文翻译：用同一歌名 / 歌手在网易云再找一遍，对齐时间轴把 tlyric 挂到每一行。
    /// 成功返回 true（doc 已被就地修改）。
    /// </summary>
    public async Task<bool> TryEnrichTranslationAsync(LyricDocument doc, string title, string artist, long durationMs, CancellationToken ct)
    {
        if (doc.HasTranslation || doc.Lines.Count == 0) return false;
        try
        {
            var q = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
            var cands = await SearchNeteaseAsync(q, ct).ConfigureAwait(false);
            var best = cands
                .Select(c => (c, s: LyricMath.Score(title, artist, durationMs, c.Title, c.Artist, c.DurationMs, true)))
                .Where(x => x.s >= AcceptScore)
                .OrderByDescending(x => x.s)
                .Select(x => x.c)
                .Take(2)
                .ToList();
            foreach (var c in best)
            {
                if (c.Fetch == null) continue;
                var (_, tlrc) = await c.Fetch(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(tlrc)) continue;
                if (AttachTranslations(doc, tlrc)) return true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("补充翻译失败: " + ex.Message);
        }
        return false;
    }

    /// <summary>把 tlyric（LRC 格式）按时间轴就近挂到主歌词每一行的 Translation 上。</summary>
    private static bool AttachTranslations(LyricDocument doc, string? tlyric)
    {
        if (string.IsNullOrWhiteSpace(tlyric) || doc.Lines.Count == 0) return false;
        var tdoc = LrcParser.Parse(tlyric, "翻译");
        if (tdoc.Lines.Count == 0) return false;

        var used = new bool[tdoc.Lines.Count];
        bool any = false;
        foreach (var line in doc.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Translation)) continue;
            int best = -1, bestDiff = 250;   // 毫秒容差
            for (int i = 0; i < tdoc.Lines.Count; i++)
            {
                if (used[i]) continue;
                int d = Math.Abs(tdoc.Lines[i].TimeMs - line.TimeMs);
                if (d <= bestDiff) { bestDiff = d; best = i; }
            }
            if (best >= 0)
            {
                var t = tdoc.Lines[best].Text.Trim();
                if (t.Length > 0)
                {
                    line.Translation = t;
                    used[best] = true;
                    any = true;
                }
            }
        }
        return any;
    }

    // ------------------------------------------------------------------ 搜索源

    private static async Task<List<LyricHit>> SafeSearch(Func<Task<List<LyricHit>>> f)
    {
        try { return await f().ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Warn("歌词搜索源失败: " + ex.Message); return new List<LyricHit>(); }
    }

    // ---------------- 网易云音乐 ----------------

    private async Task<List<LyricHit>> SearchNeteaseAsync(string q, CancellationToken ct)
    {
        var url = $"https://music.163.com/api/search/get?s={Uri.EscapeDataString(q)}&type=1&limit=10&offset=0";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
        req.Headers.TryAddWithoutValidation("Cookie", "os=pc; appver=8.9.70");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        var list = new List<LyricHit>();
        if (!doc.RootElement.TryGetProperty("result", out var result)) return list;
        if (!result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in songs.EnumerateArray())
        {
            try
            {
                long id = s.GetProperty("id").GetInt64();
                string name = s.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                long dur = s.TryGetProperty("duration", out var d) ? d.GetInt64() : 0;
                string artists = "";
                if (s.TryGetProperty("artists", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    artists = string.Join("/", arr.EnumerateArray().Select(a => a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : ""));
                list.Add(new LyricHit
                {
                    Source = "网易云",
                    Title = name,
                    Artist = artists,
                    DurationMs = dur,
                    HasSynced = true,
                    Fetch = c => FetchNeteaseLyricAsync(id, c),
                });
            }
            catch { /* 单条解析失败忽略 */ }
        }
        return list;
    }

    private async Task<(string? lrc, string? tlyric)> FetchNeteaseLyricAsync(long id, CancellationToken ct)
    {
        var url = $"https://music.163.com/api/song/lyric?id={id}&lv=1&kv=1&tv=-1";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
        req.Headers.TryAddWithoutValidation("Cookie", "os=pc; appver=8.9.70");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        string? lrc = null, tlrc = null;
        if (doc.RootElement.TryGetProperty("lrc", out var lrcEl) && lrcEl.TryGetProperty("lyric", out var l))
            lrc = l.GetString();
        if (doc.RootElement.TryGetProperty("tlyric", out var tEl) && tEl.TryGetProperty("lyric", out var t))
            tlrc = t.GetString();
        return (lrc, tlrc);
    }

    // ---------------- LRCLIB ----------------

    private async Task<List<LyricHit>> SearchLrclibAsync(string title, string artist, CancellationToken ct)
    {
        var url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title);
        if (!string.IsNullOrWhiteSpace(artist)) url += "&artist_name=" + Uri.EscapeDataString(artist);
        return await FetchLrclibListAsync(url, ct).ConfigureAwait(false);
    }

    private async Task<List<LyricHit>> SearchLrclibByQueryAsync(string q, CancellationToken ct)
    {
        var url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(q);
        return await FetchLrclibListAsync(url, ct).ConfigureAwait(false);
    }

    private async Task<List<LyricHit>> FetchLrclibListAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "TopLyric/1.0 (Windows desktop status-bar lyrics)");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        var list = new List<LyricHit>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            try
            {
                string tn = s.TryGetProperty("trackName", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
                string an = s.TryGetProperty("artistName", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
                long dur = s.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? (long)(d.GetDouble() * 1000) : 0;
                string? synced = s.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString() : null;
                bool instrumental = s.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True;
                list.Add(new LyricHit
                {
                    Source = "LRCLIB",
                    Title = tn,
                    Artist = an,
                    DurationMs = dur,
                    Instrumental = instrumental,
                    HasSynced = !string.IsNullOrWhiteSpace(synced),
                    Lrc = string.IsNullOrWhiteSpace(synced) ? null : synced,
                });
            }
            catch { }
        }
        return list;
    }

    // ------------------------------------------------------------------ 缓存

    public static string CacheKey(string title, string artist)
    {
        var raw = LyricMath.NormalizeTitle(title) + "|" + string.Join(",", LyricMath.SplitArtists(artist).OrderBy(x => x));
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
    }

    private string CachePath(string key) => Path.Combine(_cacheDir, key + ".json");

    private bool TryReadCache(string key, out LyricDocument? doc)
    {
        doc = null;
        try
        {
            var p = CachePath(key);
            if (!File.Exists(p)) return false;
            var env = JsonSerializer.Deserialize<CacheEnvelope>(File.ReadAllText(p));
            if (env?.Doc == null) return false;
            if ((DateTime.Now - env.SavedAt).TotalDays > 30) return false;
            if (!env.Doc.Source.Contains("缓存")) env.Doc.Source += "·缓存";
            doc = env.Doc;
            return true;
        }
        catch { return false; }
    }

    private void WriteCache(string key, LyricDocument doc, string title, string artist)
    {
        try
        {
            var env = new CacheEnvelope { Doc = doc, QueryTitle = title, QueryArtist = artist, SavedAt = DateTime.Now };
            File.WriteAllText(CachePath(key), JsonSerializer.Serialize(env));
        }
        catch (Exception ex) { Log.Warn("写歌词缓存失败: " + ex.Message); }
    }

    /// <summary>外部补充翻译后，把最新文档写回磁盘缓存。</summary>
    public void SaveCache(string title, string artist, LyricDocument doc)
    {
        try { WriteCache(CacheKey(title, artist), doc, title, artist); } catch { }
    }

    public (int count, long bytes) GetCacheStats()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists) return (0, 0);
            var files = dir.GetFiles("*.json");
            return (files.Length, files.Sum(f => f.Length));
        }
        catch { return (0, 0); }
    }

    public int ClearCache()
    {
        int n = 0;
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (dir.Exists)
                foreach (var f in dir.GetFiles("*.json")) { try { f.Delete(); n++; } catch { } }
        }
        catch { }
        return n;
    }
}
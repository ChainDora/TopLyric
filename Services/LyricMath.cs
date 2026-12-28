using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace TopLyric.Services;

/// <summary>歌名 / 歌手归一化与歌词候选打分，用来从多个搜索结果里挑出正确版本。</summary>
public static partial class LyricMath
{
    [GeneratedRegex(@"[\(（\[【].*?[\)）\]】]")]
    private static partial Regex BracketRegex();

    public static string NormalizeTitle(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = BracketRegex().Replace(s, " "); // 去掉 (Live) /（伴奏）/【DJ版】等
        s = Regex.Replace(s, @"\s*[-–—]\s*(live|remix|伴奏|纯音乐|demo|现场|cover|翻唱|治愈版|女声版|男声版).*$", " ", RegexOptions.IgnoreCase);
        s = s.ToLowerInvariant();
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    public static string[] SplitArtists(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return Array.Empty<string>();
        var parts = Regex.Split(s.ToLowerInvariant(), @"\s*(?:/|,|，|、|&|;|；|\bfeat\.?\b|\bft\.?\b|\bwith\b)\s*");
        return parts
            .Select(p => new string(p.Where(char.IsLetterOrDigit).ToArray()))
            .Where(p => p.Length > 0)
            .ToArray();
    }

    public static bool ArtistMatch(string? a, string? b)
    {
        var ta = SplitArtists(a);
        var tb = SplitArtists(b);
        if (ta.Length == 0 || tb.Length == 0) return false;
        foreach (var x in ta)
            foreach (var y in tb)
                if (x == y || (x.Length >= 2 && y.Length >= 2 && (x.Contains(y) || y.Contains(x)))) return true;
        return false;
    }

    public static double Score(string qTitle, string qArtist, long qDurationMs,
        string cTitle, string cArtist, long cDurationMs, bool hasSynced)
    {
        var qt = NormalizeTitle(qTitle);
        var ct = NormalizeTitle(cTitle);
        if (qt.Length == 0 || ct.Length == 0) return 0;

        double title;
        if (ct == qt) title = 0.55;
        else if (ct.Length >= 2 && qt.Length >= 2 && (ct.Contains(qt) || qt.Contains(ct))) title = 0.38;
        else return 0;

        double artist;
        bool qHasArtist = SplitArtists(qArtist).Length > 0;
        bool cHasArtist = SplitArtists(cArtist).Length > 0;
        if (!qHasArtist) artist = 0.15;                 // 查询没有歌手：中性
        else if (ArtistMatch(qArtist, cArtist)) artist = 0.30;
        else artist = cHasArtist ? 0.0 : 0.05;

        double dur = 0;
        if (qDurationMs > 30_000 && cDurationMs > 30_000)
        {
            var diff = Math.Abs(qDurationMs - cDurationMs);
            if (diff <= 2000) dur = 0.15;
            else if (diff <= 5000) dur = 0.07;
            else if (diff > 12000) dur = -0.30;         // 明显不同版本
        }

        return title + artist + dur + (hasSynced ? 0.05 : 0);
    }
}
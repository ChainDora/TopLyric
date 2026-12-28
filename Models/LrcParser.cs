using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TopLyric.Models;

/// <summary>解析 LRC 时间轴歌词：[mm:ss.xx] / [mm:ss:xx] / [mm:ss]，一行可带多个时间标签。</summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex TimeTagRegex();

    public static LyricDocument Parse(string? lrc, string source)
    {
        var doc = new LyricDocument { Source = source, SavedAt = DateTime.Now };
        if (string.IsNullOrWhiteSpace(lrc)) return doc;
        if (lrc[0] == '\uFEFF') lrc = lrc[1..];

        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] != '[') continue;
            var matches = TimeTagRegex().Matches(line);
            if (matches.Count == 0) continue;
            var text = TimeTagRegex().Replace(line, "").Trim();
            if (text.Length == 0) continue;

            foreach (Match m in matches)
            {
                int mm = int.Parse(m.Groups[1].Value);
                int ss = int.Parse(m.Groups[2].Value);
                int frac = 0;
                if (m.Groups[3].Success)
                {
                    var f = m.Groups[3].Value;
                    frac = f.Length switch
                    {
                        1 => int.Parse(f) * 100,
                        2 => int.Parse(f) * 10,
                        _ => int.Parse(f[..3]),
                    };
                }
                lines.Add(new LyricLine { TimeMs = mm * 60000 + ss * 1000 + frac, Text = text });
            }
        }

        lines.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        var result = new List<LyricLine>(lines.Count);
        foreach (var l in lines)
        {
            if (result.Count > 0 && result[^1].TimeMs == l.TimeMs && result[^1].Text == l.Text) continue;
            result.Add(l);
        }
        doc.Lines = result;
        return doc;
    }
}
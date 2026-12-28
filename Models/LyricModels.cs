using System;
using System.Collections.Generic;
using System.Linq;

namespace TopLyric.Models;

public sealed class LyricLine
{
    public int TimeMs { get; set; }
    public string Text { get; set; } = "";
    public string? Translation { get; set; }   // 译文（可为空）
}

public sealed class LyricDocument
{
    public List<LyricLine> Lines { get; set; } = new();
    public bool Instrumental { get; set; }
    public string Source { get; set; } = "";
    public string MatchedTitle { get; set; } = "";
    public string MatchedArtist { get; set; } = "";
    public long MatchedDurationMs { get; set; }
    public DateTime SavedAt { get; set; }

    public bool HasTimedLines => Lines is { Count: > 0 };
    public bool HasTranslation => Lines.Any(l => !string.IsNullOrWhiteSpace(l.Translation));
}
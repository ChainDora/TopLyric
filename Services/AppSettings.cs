using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopLyric.Services;

public sealed class AppSettings
{
    public double FontSize { get; set; } = 16;
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public string FontWeight { get; set; } = "SemiBold";       // Regular / Medium / SemiBold / Bold
    public string TextColor { get; set; } = "#FFFFFF";
    public double StrokeThickness { get; set; } = 2.2;
    public double BackdropOpacity { get; set; } = 0;          // 0 ~ 0.8，0 = 无背景
    public string BackdropStyle { get; set; } = "bar";         // bar = 全宽黑条, pill = 跟随文字的胶囊（opacity>0 时生效）
    public double PositionX { get; set; } = 0.5;              // 0 = 靠左，0.5 = 居中，1 = 靠右；歌词块中心的横向位置
    public double TopOffset { get; set; } = 0;                // 距屏幕顶部的偏移（DIP，0 ~ 80）
    public string ScreenDevice { get; set; } = "";            // "" = 主显示器；否则为显示器 DeviceName（如 \\.\DISPLAY1）
    public bool ShowNoteIcon { get; set; } = true;
    public bool AutoHideWhenIdle { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    public bool TranslationEnabled { get; set; } = true;      // 外语歌显示翻译（隔句交替）
    public int LyricOffsetMs { get; set; } = 0;               // 全局默认延迟
    public Dictionary<string, int> SongOffsets { get; set; } = new();  // 单曲延迟记忆：SongKey -> ms
    public bool Locked { get; set; } = true;                  // true = 鼠标点击穿透
    public bool FirstRunDone { get; set; } = false;

    // 运行时状态，不落盘
    [JsonIgnore] public bool ShowLyrics { get; set; } = true;
    [JsonIgnore] public bool DemoMode { get; set; } = false;
}

public sealed class SettingsManager
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new AppSettings();
            if (Current.SongOffsets == null) Current.SongOffsets = new Dictionary<string, int>();
            if (string.IsNullOrWhiteSpace(Current.FontWeight)) Current.FontWeight = "SemiBold";
            if (string.IsNullOrWhiteSpace(Current.BackdropStyle)) Current.BackdropStyle = "bar";
        }
        catch (Exception ex)
        {
            Log.Error("读取设置失败，使用默认值", ex);
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(Current, JsonOpts));
        }
        catch (Exception ex)
        {
            Log.Error("保存设置失败", ex);
        }
    }
}
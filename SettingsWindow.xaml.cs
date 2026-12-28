using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TopLyric.Services;

namespace TopLyric;

public partial class SettingsWindow : Window
{
    private readonly MainWindow _owner;
    private readonly SettingsManager _settings;
    private bool _sync;

    private AppSettings S => _settings.Current;

    /// <summary>主题预设：文字颜色、描边、背景样式、背景不透明度。</summary>
    private static readonly (string Color, double Stroke, string Style, double Opacity)[] Themes =
    {
        ("#FFFFFF", 2.2, "none", 0),
        ("#8FD3FF", 1.3, "pill", 0.22),
        ("#FFD166", 1.6, "pill", 0.25),
        ("#FFA6C9", 1.6, "pill", 0.25),
        ("#00D1B2", 1.8, "pill", 0.22),
    };

    public SettingsWindow(MainWindow owner, SettingsManager settings)
    {
        _owner = owner;
        _settings = settings;
        InitializeComponent();
        InitCombos();
        Activated += (_, _) => RefreshStatus();
    }

    private static ComboBoxItem Item(string label, string tag) => new() { Content = label, Tag = tag };

    private void InitCombos()
    {
        WeightCombo.Items.Add(Item("常规", "Regular"));
        WeightCombo.Items.Add(Item("中等（推荐）", "SemiBold"));
        WeightCombo.Items.Add(Item("加粗", "Bold"));

        FontCombo.Items.Add(Item("微软雅黑 UI（推荐）", "Microsoft YaHei UI"));
        FontCombo.Items.Add(Item("微软雅黑", "Microsoft YaHei"));
        FontCombo.Items.Add(Item("等线", "DengXian"));
        FontCombo.Items.Add(Item("楷体", "KaiTi"));
        FontCombo.Items.Add(Item("宋体", "SimSun"));
        FontCombo.Items.Add(Item("黑体", "SimHei"));
        FontCombo.Items.Add(Item("Segoe UI", "Segoe UI"));

        ColorCombo.Items.Add(Item("纯白  #FFFFFF", "#FFFFFF"));
        ColorCombo.Items.Add(Item("Flyme 青  #00D1B2", "#00D1B2"));
        ColorCombo.Items.Add(Item("暖黄  #FFD166", "#FFD166"));
        ColorCombo.Items.Add(Item("天蓝  #8FD3FF", "#8FD3FF"));
        ColorCombo.Items.Add(Item("樱粉  #FFA6C9", "#FFA6C9"));
        ColorCombo.Items.Add(Item("自定义（右侧输入）", ""));

        StrokeCombo.Items.Add(Item("无", "0"));
        StrokeCombo.Items.Add(Item("细", "1.3"));
        StrokeCombo.Items.Add(Item("中等（推荐）", "2.2"));
        StrokeCombo.Items.Add(Item("粗", "3.2"));

        BackdropCombo.Items.Add(Item("无（只有文字）", "none"));
        BackdropCombo.Items.Add(Item("全宽黑条", "bar"));
        BackdropCombo.Items.Add(Item("胶囊（跟随文字）", "pill"));

        RefreshScreens();
    }

    private void RefreshScreens()
    {
        ScreenCombo.Items.Clear();
        foreach (var (device, label) in _owner.GetScreenChoices())
            ScreenCombo.Items.Add(Item(label, device));
    }

    /// <summary>从设置同步所有控件（外部修改设置时也会调用）。</summary>
    public void SyncFromSettings()
    {
        if (FontCombo.Items.Count == 0) return;
        _sync = true;
        try
        {
            var s = S;
            SizeSlider.Value = Math.Clamp(s.FontSize, SizeSlider.Minimum, SizeSlider.Maximum);
            SizeValue.Text = Math.Round(s.FontSize).ToString("0");

            int wi = FindTag(WeightCombo, s.FontWeight);
            WeightCombo.SelectedIndex = wi >= 0 ? wi : 1;

            int fi = FindTag(FontCombo, s.FontFamily);
            FontCombo.SelectedIndex = fi >= 0 ? fi : 0;

            var hex = NormalizeHex(s.TextColor) ?? "#FFFFFF";
            int ci = FindTag(ColorCombo, hex);
            ColorCombo.SelectedIndex = ci >= 0 ? ci : ColorCombo.Items.Count - 1;
            ColorHexBox.Text = hex;

            StrokeCombo.SelectedIndex = FindClosest(StrokeCombo, s.StrokeThickness);

            bool backdropOn = s.BackdropOpacity > 0.004;
            string bstyle = !backdropOn ? "none" : (s.BackdropStyle == "pill" ? "pill" : "bar");
            int bi = FindTag(BackdropCombo, bstyle);
            BackdropCombo.SelectedIndex = bi >= 0 ? bi : 0;
            BackdropSlider.IsEnabled = backdropOn;
            BackdropSlider.Value = Math.Clamp(backdropOn ? s.BackdropOpacity * 100 : 20, 10, 80);
            BackdropValue.Text = backdropOn ? $"{Math.Round(s.BackdropOpacity * 100)}%" : "0%";

            int posPct = (int)Math.Clamp(Math.Round(s.PositionX * 100), 0, 100);
            PosSlider.Value = posPct;
            PosValue.Text = PosLabel(posPct);
            TopSlider.Value = Math.Clamp(Math.Round(s.TopOffset), 0, 80);
            TopValue.Text = $"{Math.Round(s.TopOffset)} px";

            // 显示屏幕
            if (ScreenCombo.Items.Count == 0) RefreshScreens();
            int si = FindTag(ScreenCombo, s.ScreenDevice);
            if (si < 0)
            {
                // 未指定或已断开：选主显示器（第一项里 primary 通常是主屏，但顺序不保证，回退第一项）
                si = 0;
                for (int i = 0; i < ScreenCombo.Items.Count; i++)
                {
                    if (ScreenCombo.Items[i] is ComboBoxItem it && it.Content is string lbl && lbl.StartsWith("主显示器"))
                    {
                        si = i;
                        break;
                    }
                }
            }
            ScreenCombo.SelectedIndex = si;

            NoteCheck.IsChecked = s.ShowNoteIcon;
            AutoHideCheck.IsChecked = s.AutoHideWhenIdle;
            FullscreenCheck.IsChecked = s.HideInFullscreen;
            TranslationCheck.IsChecked = s.TranslationEnabled;

            var info = _owner.GetOffsetInfo();
            OffsetSlider.Value = Math.Clamp(info.offset, -3000, 3000);
            OffsetValue.Text = FmtOffset(info.offset);
            OffsetCtx.Text = OffsetContextText(info.perSong, info.songLabel);
        }
        finally
        {
            _sync = false;
        }
        RefreshStatus();
        UpdatePreview();
    }

    private static string OffsetContextText(bool perSong, string songLabel)
    {
        if (perSong) return $"当前歌曲单独记忆：{songLabel}";
        return songLabel.Length > 0 ? $"全局默认（{songLabel} 未单独设置）" : "全局默认（无歌曲播放时修改的是全局值）";
    }

    private void RefreshStatus()
    {
        StatusText.Text = _owner.DescribeLyricStatus();
        var (count, bytes) = _owner.GetLyricCacheStats();
        ClearCacheBtn.Content = count > 0 ? $"清除歌词缓存（{count} 条 · {FormatBytes(bytes)}）" : "清除歌词缓存（暂无）";
        ClearCacheBtn.IsEnabled = count > 0;
        AutoStartCheck.IsChecked = AutoStart.IsEnabled();
        HotkeyStatusText.Text = "快捷键状态：" + _owner.GetHotkeySummary();
    }

    private void UpdatePreview()
    {
        var s = S;
        var color = MainWindow.ParseColor(s.TextColor, Colors.White);
        string style = s.BackdropOpacity > 0.004 ? (s.BackdropStyle == "pill" ? "pill" : "bar") : "none";
        PreviewLyric.Configure(s.FontFamily, s.FontSize, s.FontWeight, color, s.StrokeThickness, s.ShowNoteIcon,
            s.PositionX, style, s.BackdropOpacity);
        PreviewLyric.SetNoteActive(true);
        PreviewLyric.SetText("晚风轻轻吹过 路灯一盏盏亮起");
        double pt = 16 + Math.Clamp(s.TopOffset, 0, 44);
        if (Math.Abs(PreviewLyric.Margin.Top - pt) > 0.1)
        {
            PreviewLyric.Margin = new Thickness(0, pt, 0, 0);
            PreviewStrip.Margin = new Thickness(0, pt, 0, 0);
        }
        PreviewStrip.Opacity = style == "bar" ? Math.Clamp(s.BackdropOpacity, 0, 0.9) : 0;
    }

    // ------------------------------------------------------------------ 事件

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyUi();
    private void OnComboChanged(object sender, SelectionChangedEventArgs e) => ApplyUi();
    private void OnCheckClick(object sender, RoutedEventArgs e) => ApplyUi();

    private void OnColorHexLostFocus(object sender, RoutedEventArgs e) => ApplyUi();

    private void OnColorHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyUi();
    }

    private void OnResetOffsetClick(object sender, RoutedEventArgs e)
    {
        OffsetSlider.Value = 0;   // 触发 ValueChanged → ApplyUi
    }

    private void OnPosPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && double.TryParse(b.Tag as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
            PosSlider.Value = pct;   // 触发 ValueChanged → ApplyUi
    }

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !int.TryParse(b.Tag as string, out var idx)) return;
        if (idx < 0 || idx >= Themes.Length) return;
        var theme = Themes[idx];
        var s = S;
        s.TextColor = theme.Color;
        s.StrokeThickness = theme.Stroke;
        s.BackdropStyle = theme.Style;
        s.BackdropOpacity = theme.Opacity;
        _owner.CommitSettings(false);
        SyncFromSettings();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _owner.OpenLyricSearch();
        RefreshStatus();
        SyncFromSettings();
    }

    private void OnRematchClick(object sender, RoutedEventArgs e)
    {
        _owner.ReMatch();
        RefreshStatus();
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        _owner.ClearLyricCache();
        RefreshStatus();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        var s = S;
        s.FontSize = d.FontSize;
        s.FontFamily = d.FontFamily;
        s.FontWeight = d.FontWeight;
        s.TextColor = d.TextColor;
        s.StrokeThickness = d.StrokeThickness;
        s.BackdropOpacity = d.BackdropOpacity;
        s.BackdropStyle = d.BackdropStyle;
        s.PositionX = d.PositionX;
        s.TopOffset = d.TopOffset;
        s.ShowNoteIcon = d.ShowNoteIcon;
        _owner.CommitSettings(false);
        SyncFromSettings();
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ 控件 → 设置

    private void ApplyUi()
    {
        if (_sync || !IsLoaded) return;
        if (WeightCombo.SelectedItem is not ComboBoxItem weightItem ||
            FontCombo.SelectedItem is not ComboBoxItem fontItem ||
            StrokeCombo.SelectedItem is not ComboBoxItem strokeItem ||
            BackdropCombo.SelectedItem is not ComboBoxItem backdropItem)
            return;

        // 颜色下拉选到预设：把色值写进输入框
        if (ColorCombo.SelectedItem is ComboBoxItem colorItem && !string.IsNullOrEmpty(colorItem.Tag as string)
            && NormalizeHex(ColorHexBox.Text) != (string?)colorItem.Tag)
        {
            _sync = true;
            ColorHexBox.Text = (string)colorItem.Tag!;
            _sync = false;
        }

        var s = S;
        s.FontSize = Math.Round(SizeSlider.Value);
        s.FontWeight = weightItem.Tag as string ?? "SemiBold";
        s.FontFamily = fontItem.Tag as string ?? "Microsoft YaHei UI";
        s.StrokeThickness = ParseDouble(strokeItem.Tag as string, 2.2);
        s.PositionX = Math.Round(PosSlider.Value) / 100.0;
        s.TopOffset = Math.Round(TopSlider.Value);
        s.ShowNoteIcon = NoteCheck.IsChecked == true;
        s.AutoHideWhenIdle = AutoHideCheck.IsChecked == true;
        s.HideInFullscreen = FullscreenCheck.IsChecked == true;
        s.TranslationEnabled = TranslationCheck.IsChecked == true;

        string bstyle = backdropItem.Tag as string ?? "none";
        bool backdropOn = bstyle != "none";
        BackdropSlider.IsEnabled = backdropOn;
        if (backdropOn)
        {
            s.BackdropStyle = bstyle;
            s.BackdropOpacity = Math.Round(BackdropSlider.Value) / 100.0;
        }
        else
        {
            s.BackdropOpacity = 0;
        }

        if (ScreenCombo.SelectedItem is ComboBoxItem screenItem && screenItem.Tag is string dev)
            s.ScreenDevice = dev;

        // 歌词延迟：有歌在放 → 写当前歌曲的单独延迟；没歌 → 写全局默认
        _owner.SetOffsetValue((int)Math.Round(OffsetSlider.Value));

        var hex = NormalizeHex(ColorHexBox.Text);
        if (hex != null) s.TextColor = hex;

        // 开机自启（仅在状态不一致时写注册表）
        bool wantAuto = AutoStartCheck.IsChecked == true;
        if (wantAuto != AutoStart.IsEnabled()) AutoStart.Set(wantAuto);

        // 依赖状态与数值显示
        SizeValue.Text = Math.Round(s.FontSize).ToString("0");
        BackdropValue.Text = backdropOn ? $"{Math.Round(s.BackdropOpacity * 100)}%" : "0%";
        PosValue.Text = PosLabel((int)Math.Round(PosSlider.Value));
        TopValue.Text = $"{s.TopOffset:0} px";
        var info = _owner.GetOffsetInfo();
        OffsetValue.Text = FmtOffset(info.offset);
        OffsetCtx.Text = OffsetContextText(info.perSong, info.songLabel);

        if (hex != null)
        {
            int ci = FindTag(ColorCombo, hex);
            int want = ci >= 0 ? ci : ColorCombo.Items.Count - 1;
            if (ColorCombo.SelectedIndex != want)
            {
                _sync = true;
                ColorCombo.SelectedIndex = want;
                _sync = false;
            }
        }

        UpdatePreview();
        _owner.CommitSettings(false);
    }

    // ------------------------------------------------------------------ 小工具

    private static double ParseDouble(string? s, double fallback) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static string FmtOffset(int ms) => ms > 0 ? $"+{ms} ms" : $"{ms} ms";

    private static string PosLabel(int pct)
    {
        var name = pct <= 12 ? "靠左" : pct <= 42 ? "中左" : pct < 58 ? "居中" : pct < 90 ? "中右" : "靠右";
        return $"{name} {pct}%";
    }

    private static string FormatBytes(long b) =>
        b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:0.#} KB" : $"{b / 1048576.0:0.##} MB";

    private static int FindTag(ComboBox cb, string tag)
    {
        for (int i = 0; i < cb.Items.Count; i++)
            if (cb.Items[i] is ComboBoxItem it && string.Equals(it.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private static int FindClosest(ComboBox cb, double value)
    {
        int best = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < cb.Items.Count; i++)
        {
            if (cb.Items[i] is ComboBoxItem it && double.TryParse(it.Tag as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                var d = Math.Abs(v - value);
                if (d < bestDiff) { bestDiff = d; best = i; }
            }
        }
        return best;
    }

    private static string? NormalizeHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length == 4) t = "#" + string.Concat(t[1], t[1], t[2], t[2], t[3], t[3]);
        if (t.Length != 7) return null;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(t[i])) return null;
        return t.ToUpperInvariant();
    }
}
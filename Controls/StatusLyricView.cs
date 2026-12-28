using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TopLyric.Controls;

/// <summary>
/// 顶部状态栏歌词的单行渲染控件：
/// 左侧 ♪ 图标 + 单行歌词（描边 + 柔和阴影），超出宽度时循环滚动，切句淡入。
/// 支持自由横向位置、字重、以及跟随文字宽度的胶囊背景。
/// </summary>
public sealed class StatusLyricView : FrameworkElement
{
    private const double PadX = 16;
    private const double IconGap = 7;
    private const double ScrollGap = 56;
    private const double ScrollSpeed = 46;     // DIP / 秒
    private const double ScrollDelayMs = 1200;
    private const double FadeMs = 170;

    private string _fontFamily = "Microsoft YaHei UI";
    private double _fontSize = 16;
    private string _fontWeight = "SemiBold";
    private Color _fillColor = Colors.White;
    private double _strokeThickness = 2.2;
    private bool _showNote = true;
    private double _positionX = 0.5;              // 0 = 靠左, 0.5 = 居中, 1 = 靠右；歌词块中心的横向位置
    private string _backdropStyle = "none";       // none / bar / pill（bar 由窗口全宽背景条绘制，这里只画 pill）
    private double _backdropOpacity;

    private string _text = "";
    private bool _noteActive = true;

    // 渲染缓存
    private FormattedText? _ft;
    private Geometry? _geo;
    private Geometry _noteGeo = Geometry.Empty;
    private bool _formattedValid;
    private double _lastDpi = -1;
    private double _textWidth;
    private SolidColorBrush _fillBrush = Brushes.White;
    private SolidColorBrush _strokeBrush = Brushes.Black;
    private SolidColorBrush _shadowBrush = Brushes.Black;
    private Pen? _strokePen;

    // 动画状态
    private long _textSetTick;
    private long _scrollEpochTick;
    private bool _marquee;
    private bool _loopRunning;

    public StatusLyricView()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        BuildBrushes();
    }

    public string Text => _text;

    public void Configure(string fontFamily, double fontSize, string fontWeight, Color fill, double stroke,
        bool showNote, double positionX, string backdropStyle, double backdropOpacity)
    {
        positionX = Math.Clamp(positionX, 0, 1);
        fontWeight = string.IsNullOrWhiteSpace(fontWeight) ? "SemiBold" : fontWeight;
        backdropStyle = string.IsNullOrWhiteSpace(backdropStyle) ? "none" : backdropStyle;
        backdropOpacity = Math.Clamp(backdropOpacity, 0, 0.9);

        bool changed = _fontFamily != fontFamily || Math.Abs(_fontSize - fontSize) > 0.001 || _fontWeight != fontWeight
                       || _fillColor != fill || Math.Abs(_strokeThickness - stroke) > 0.001 || _showNote != showNote
                       || Math.Abs(_positionX - positionX) > 0.0005 || _backdropStyle != backdropStyle
                       || Math.Abs(_backdropOpacity - backdropOpacity) > 0.001;
        if (!changed) return;

        bool fontChanged = _fontFamily != fontFamily || Math.Abs(_fontSize - fontSize) > 0.001 || _fontWeight != fontWeight;
        _fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei UI" : fontFamily;
        _fontSize = Math.Max(8, fontSize);
        _fontWeight = fontWeight;
        _fillColor = fill;
        _strokeThickness = Math.Max(0, stroke);
        _showNote = showNote;
        _positionX = positionX;
        _backdropStyle = backdropStyle;
        _backdropOpacity = backdropOpacity;
        BuildBrushes();
        if (fontChanged) _formattedValid = false;
        _scrollEpochTick = Environment.TickCount64;
        Reevaluate();
        InvalidateVisual();
    }

    public void SetText(string? text)
    {
        text = (text ?? "").Trim();
        if (text == _text) return;
        _text = text;
        var now = Environment.TickCount64;
        _textSetTick = now;
        _scrollEpochTick = now;
        _formattedValid = false;
        Reevaluate();
        InvalidateVisual();
    }

    public void SetNoteActive(bool active)
    {
        if (_noteActive == active) return;
        _noteActive = active;
        InvalidateVisual();
    }

    private void BuildBrushes()
    {
        _fillBrush = new SolidColorBrush(_fillColor);
        _fillBrush.Freeze();
        _strokeBrush = new SolidColorBrush(Color.FromArgb(235, 6, 8, 12));
        _strokeBrush.Freeze();
        _shadowBrush = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
        _shadowBrush.Freeze();
        if (_strokeThickness > 0.05)
        {
            _strokePen = new Pen(_strokeBrush, _strokeThickness)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            _strokePen.Freeze();
        }
        else
        {
            _strokePen = null;
        }
    }

    private static FontWeight ToFontWeight(string? name) => name switch
    {
        "Regular" => FontWeights.Normal,
        "Medium" => FontWeights.Medium,
        "Bold" => FontWeights.Bold,
        _ => FontWeights.SemiBold,
    };

    /// <summary>手绘八分音符（16×16 坐标系），不依赖字体，保证任何机器都能画出来。</summary>
    private static Geometry BuildNoteGeometry()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        var head = new EllipseGeometry(new Point(5.5, 12.3), 3.05, 2.25);
        head.Transform = new RotateTransform(-22, 5.5, 12.3);
        group.Children.Add(head);
        group.Children.Add(Geometry.Parse("M9.15,1.3 L10.75,1.3 L10.75,11.0 L9.15,11.0 Z"));
        group.Children.Add(Geometry.Parse("M10.75,1.3 C12.9,2.1 14.4,3.9 14.75,6.5 C14.9,7.55 13.65,7.75 13.4,6.65 C12.85,4.55 11.9,3.4 10.75,2.95 Z"));
        group.Freeze();
        return group;
    }

    private double NoteSize => _fontSize * 0.95;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Reevaluate();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _formattedValid = false;
        Reevaluate();
        InvalidateVisual();
    }

    private void EnsureFormatted()
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_formattedValid && Math.Abs(_lastDpi - dpi) < 0.0001) return;
        _lastDpi = dpi;

        var typeface = new Typeface(new FontFamily(_fontFamily), FontStyles.Normal, ToFontWeight(_fontWeight), FontStretches.Normal);
        _ft = new FormattedText(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, _fontSize, _fillBrush, dpi);
        _geo = _ft.BuildGeometry(new Point(0, 0));
        _geo.Freeze();
        _textWidth = _ft.WidthIncludingTrailingWhitespace;

        if (_noteGeo.IsEmpty()) _noteGeo = BuildNoteGeometry();
        _noteGeo.Freeze();
        _formattedValid = true;
    }

    private double IconWidth => _showNote ? NoteSize + IconGap : 0;

    /// <summary>根据当前位置设置算出的横向布局。</summary>
    private struct Metrics
    {
        public double Center;       // 期望的歌词块中心 X
        public double RegionX;      // 允许占用的区域左边界（含 ♪ 图标）
        public double RegionW;      // 允许占用的区域宽度
        public double TextAvail;    // 文字可用宽度（区域宽度 - 图标）
        public double IconX;
        public double TextX;
    }

    private Metrics CalcMetrics()
    {
        var m = new Metrics();
        double availW = ActualWidth - PadX * 2;
        if (availW < 40) return m;

        double center = PadX + availW * Math.Clamp(_positionX, 0, 1);
        // 以 center 为中心、尽量对称地取一块可用区域（受屏幕左右边界限制）
        double regionW = Math.Min(availW, 2 * Math.Min(center - PadX, ActualWidth - PadX - center));
        double minW = availW * 0.45;
        double regionX;
        if (regionW >= minW)
        {
            regionX = center - regionW / 2;
        }
        else
        {
            regionW = Math.Min(availW, minW);
            regionX = Math.Clamp(center - regionW / 2, PadX, ActualWidth - PadX - regionW);
        }

        m.Center = center;
        m.RegionX = regionX;
        m.RegionW = regionW;
        m.TextAvail = Math.Max(0, regionW - IconWidth);

        bool marquee = _textWidth > m.TextAvail + 0.5;
        if (marquee)
        {
            m.IconX = regionX;
            m.TextX = regionX + IconWidth;
        }
        else
        {
            double totalW = IconWidth + _textWidth;
            double gx = Math.Clamp(center - totalW / 2, PadX, Math.Max(PadX, ActualWidth - PadX - totalW));
            m.IconX = gx;
            m.TextX = gx + IconWidth;
        }
        return m;
    }

    /// <summary>当前歌词块（含图标）的实际中心 X（DIP），供拖拽定位使用。</summary>
    public double VisualCenterX
    {
        get
        {
            if (ActualWidth < 40) return ActualWidth / 2;
            if (!_formattedValid) EnsureFormatted();
            var m = CalcMetrics();
            bool marquee = _textWidth > m.TextAvail + 0.5;
            if (marquee) return m.RegionX + m.RegionW / 2;
            return m.IconX + (IconWidth + _textWidth) / 2;
        }
    }

    private void Reevaluate()
    {
        if (string.IsNullOrEmpty(_text) || ActualWidth < 40 || ActualHeight < 4)
        {
            _marquee = false;
            MaybeStopLoop();
            return;
        }
        EnsureFormatted();
        var m = CalcMetrics();
        _marquee = _textWidth > m.TextAvail + 0.5;
        long now = Environment.TickCount64;
        bool fadeDone = now - _textSetTick >= FadeMs;
        if (_marquee || !fadeDone) StartLoop();
        else MaybeStopLoop();
    }

    private void StartLoop()
    {
        if (_loopRunning) return;
        _loopRunning = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void MaybeStopLoop()
    {
        if (!_loopRunning) return;
        _loopRunning = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        InvalidateVisual();
        long now = Environment.TickCount64;
        bool fadeDone = now - _textSetTick >= FadeMs;
        if (!_marquee && fadeDone) MaybeStopLoop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (string.IsNullOrEmpty(_text) || ActualWidth < 40 || ActualHeight < 4) return;
        EnsureFormatted();
        if (_ft == null || _geo == null) return;

        long now = Environment.TickCount64;
        double fade = Math.Clamp((now - _textSetTick) / FadeMs, 0, 1);
        double alpha = fade * fade * (3 - 2 * fade);
        if (alpha <= 0.004) return;

        var m = CalcMetrics();
        if (m.TextAvail < 24) return;

        bool marquee = _textWidth > m.TextAvail + 0.5;
        double yText = (ActualHeight - _ft.Height) / 2;
        double iconX = m.IconX;

        // 胶囊背景（跟随文字宽度；不随切句淡入淡出，保持稳定）
        if (_backdropStyle == "pill" && _backdropOpacity > 0.004)
        {
            double hPad = 11;
            double left, right;
            if (marquee)
            {
                left = m.RegionX;
                right = m.RegionX + m.RegionW;
            }
            else
            {
                left = m.IconX;
                right = m.IconX + IconWidth + _textWidth;
            }
            left = Math.Max(2, left - hPad);
            right = Math.Min(ActualWidth - 2, right + hPad);
            if (right > left + 10)
            {
                double top = 3, h = Math.Max(8, ActualHeight - 6);
                var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(_backdropOpacity * 255.0, 0, 255), 0, 0, 0));
                brush.Freeze();
                dc.DrawRoundedRectangle(brush, null, new Rect(left, top, right - left, h), h / 2, h / 2);
            }
        }

        dc.PushOpacity(alpha);

        if (_showNote)
        {
            double ns = NoteSize;
            double yIcon = (ActualHeight - ns) / 2 + _fontSize * 0.02;
            dc.PushOpacity(_noteActive ? 0.95 : 0.5);
            dc.PushTransform(new TranslateTransform(iconX, yIcon));
            dc.PushTransform(new ScaleTransform(ns / 16.0, ns / 16.0));
            dc.DrawGeometry(_fillBrush, null, _noteGeo);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        if (!marquee)
        {
            DrawText(dc, m.TextX, yText);
        }
        else
        {
            var region = new Rect(m.TextX, 0, m.TextAvail, ActualHeight);
            dc.PushClip(new RectangleGeometry(region));
            dc.PushOpacityMask(BuildEdgeMask(region));
            double wrap = _textWidth + ScrollGap;
            double offset = 0;
            long el = now - _scrollEpochTick - (long)ScrollDelayMs;
            if (el > 0) offset = (el / 1000.0 * ScrollSpeed) % wrap;
            for (double x = region.X - offset; x < region.Right; x += wrap)
                DrawText(dc, x, yText);
            dc.Pop(); // opacity mask
            dc.Pop(); // clip
        }

        dc.Pop(); // alpha
    }

    private void DrawText(DrawingContext dc, double x, double y)
    {
        // 柔和阴影
        dc.PushTransform(new TranslateTransform(x, y + 1.6));
        dc.DrawGeometry(_shadowBrush, null, _geo!);
        dc.Pop();

        dc.PushTransform(new TranslateTransform(x, y));
        if (_strokePen != null) dc.DrawGeometry(null, _strokePen, _geo!);
        dc.DrawGeometry(_fillBrush, null, _geo!);
        dc.Pop();
    }

    private static Brush BuildEdgeMask(Rect region)
    {
        // 绝对坐标渐变：滚动文字在可视区域两端渐隐
        var fade = Math.Min(22, Math.Max(0, region.Width * 0.12));
        var b = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(region.X, 0),
            EndPoint = new Point(region.Right, 0),
        };
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), region.X));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), region.X + fade));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), region.Right - fade));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), region.Right));
        b.Freeze();
        return b;
    }
}
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TopLyric.Services;

namespace TopLyric;

public partial class LyricSearchWindow : Window
{
    private readonly MainWindow _owner;
    private CancellationTokenSource? _cts;
    private List<LyricHit> _hits = new();

    public LyricSearchWindow(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateCurrentSong();
        AutoBtn.Visibility = _owner.HasManualOverride() ? Visibility.Visible : Visibility.Collapsed;
        if (_owner.HasCurrentSong)
        {
            QueryBox.Text = _owner.GetSearchQuery();
            QueryBox.Focus();
            QueryBox.SelectAll();
            await SearchAsync();
        }
        else
        {
            QueryBox.IsEnabled = false;
            SearchBtn.IsEnabled = false;
            UseBtn.IsEnabled = false;
            StatusLabel.Text = "当前没有正在播放的歌曲。先播放要更换歌词的歌，再来这里搜索。";
        }
    }

    private void UpdateCurrentSong()
    {
        CurrentSongText.Text = _owner.HasCurrentSong
            ? "当前歌曲：" + _owner.DescribeNowPlaying()
            : "当前没有正在播放的歌曲";
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await SearchAsync();

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SearchAsync();
    }

    private async Task SearchAsync()
    {
        var q = QueryBox.Text.Trim();
        if (q.Length == 0) return;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        StatusLabel.Text = "搜索中…";
        _hits = new List<LyricHit>();
        ResultsList.ItemsSource = null;
        UseBtn.IsEnabled = false;
        try
        {
            var list = await _owner.SearchLyricsAsync(q, ct);
            if (ct.IsCancellationRequested) return;
            _hits = list;
            ResultsList.ItemsSource = _hits;
            if (_hits.Count > 0) ResultsList.SelectedIndex = 0;
            StatusLabel.Text = _hits.Count > 0
                ? $"找到 {_hits.Count} 个版本，选中后点「使用所选歌词」（优先选时长吻合、显示「有时间轴」的）"
                : "没搜到结果，试试只填歌名，或换个关键词";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusLabel.Text = "搜索失败：" + ex.Message;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is LyricHit h)
            UseBtn.IsEnabled = h.HasSynced || h.Instrumental;
        else
            UseBtn.IsEnabled = false;
    }

    private async void OnUseClick(object sender, RoutedEventArgs e) => await ApplySelectedAsync();

    private async void OnListDoubleClick(object sender, MouseButtonEventArgs e) => await ApplySelectedAsync();

    private async Task ApplySelectedAsync()
    {
        if (ResultsList.SelectedItem is not LyricHit hit) return;
        if (!hit.HasSynced && !hit.Instrumental)
        {
            StatusLabel.Text = "这个版本没有时间轴歌词，无法同步显示，换一个吧";
            return;
        }
        UseBtn.IsEnabled = false;
        StatusLabel.Text = "正在应用所选歌词…";
        try
        {
            bool ok = await _owner.ApplyManualLyricAsync(hit, CancellationToken.None);
            if (ok)
            {
                AutoBtn.Visibility = Visibility.Visible;
                StatusLabel.Text = $"已应用：{hit.Title} - {hit.Artist}（已记住，下次自动使用）";
                await Task.Delay(450);
                Close();
            }
            else
            {
                StatusLabel.Text = "这个版本没有可用的时间轴歌词，换一个试试";
                UseBtn.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "应用失败：" + ex.Message;
            UseBtn.IsEnabled = true;
        }
    }

    private void OnAutoClick(object sender, RoutedEventArgs e)
    {
        _owner.ClearManualOverride();
        StatusLabel.Text = "已恢复自动匹配";
        AutoBtn.Visibility = Visibility.Collapsed;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
# 架构说明 · Architecture

> 适用版本：v1.2.0。本文档说明 TopLyric 的模块划分、关键数据流与设计取舍。

## 1. 总览

TopLyric 是一个常驻托盘的 WPF 小工具，所有逻辑跑在单个 UI 线程（`Dispatcher`）上，只有网络请求和 SMTC 回调会短暂切到线程池再回到 UI 线程。

```mermaid
flowchart LR
    subgraph OS["Windows"]
        SMTC["SMTC<br/>正在播放的歌曲 / 进度 / 状态"]
        SCR["显示器 / DPI"]
    end

    subgraph App["TopLyric.exe"]
        S1["SmtcService<br/>轮询 800ms + 事件"]
        S2["MainWindow<br/>调度 / 防抖 / 显隐 / 拖拽 / 多屏"]
        S3["LyricService<br/>搜索 · 打分 · 缓存 · 翻译"]
        S4["StatusLyricView<br/>单行歌词自绘"]
        S5["SettingsWindow / LyricSearchWindow"]
        S6["TrayIconManager<br/>托盘菜单"]
    end

    CACHE[("lyrics/*.json<br/>overrides.json<br/>settings.json")]

    SMTC --> S1 --> S2
    S2 --> S3 <--> CACHE
    S2 --> S4
    S2 <--> S5
    S6 --> S2
    SCR --> S2
```

## 2. 模块职责

| 模块 | 职责 |
| --- | --- |
| `Services/SmtcService.cs` | 通过 WinRT `Windows.Media.Control` 读取系统媒体会话：歌名 / 歌手 / 播放状态 / 进度；多会话时优先选 `Playing` 的那一个；暴露 `GetPositionMs()` 与 `TogglePlayPauseAsync / SkipNextAsync / SkipPrevAsync` |
| `Services/LyricService.cs` | 歌词全链路：缓存查找 → 网易云 + LRCLIB 搜索 → 打分排序 → LRC 解析 → 网易云 `tlyric` 翻译挂载 → 缓存写入；也提供手动搜索与 `ResolveHitAsync` |
| `Services/LyricMath.cs` | 歌名归一化（去括号后缀 / 标点）、歌手切分、候选打分函数 `Score` |
| `Models/LrcParser.cs` | 解析 `[mm:ss.xx]` 时间标签（一行可带多时间），排序去重 |
| `Controls/StatusLyricView.cs` | 自绘控件：`FormattedText.BuildGeometry` 描边 + 阴影；横向定位（0–1 中心点）；超宽循环滚动 + 两端渐隐；切句淡入；手绘 ♪ 图标；胶囊背景 |
| `MainWindow.xaml(.cs)` | 窗口宿主与总调度：置顶透明窗口、`WS_EX_TRANSPARENT` 穿透锁、全局热键、悬停胶囊工具条、拖拽改位置、右键菜单、防抖、非歌曲过滤、显隐状态机、低功耗降频、工作集释放、多屏定位与 DPI 换算 |
| `SettingsWindow.xaml(.cs)` | 设置界面（卡片布局 + 实时预览），修改即应用并落盘 |
| `LyricSearchWindow.xaml(.cs)` | 搜索 / 更换歌词：候选列表（歌名 / 歌手 / 时长 / 来源）、应用后写入 `overrides.json` |
| `Services/TrayIconManager.cs` | WinForms `NotifyIcon` 托盘图标 + 右键菜单（动态勾选状态） |
| `Services/Native.cs` | P/Invoke：扩展窗口样式、热键、置顶、全屏检测、显示器 DPI、`EmptyWorkingSet` |
| `Services/AppPaths.cs` / `AppSettings.cs` | 路径与日志；`settings.json` 读写（`System.Text.Json`） |

## 3. 关键数据流

### 3.1 识别正在播放

1. `SmtcService` 每 800ms 轮询 `GlobalSystemMediaTransportControlsSessionManager.GetSessions()`；同时挂接会话的 `MediaPropertiesChanged / PlaybackInfoChanged / TimelinePropertiesChanged` 事件。
2. 选会话策略：先取 `PlaybackStatus == Playing` 的，否则取 `GetCurrentSession()`。
3. **进度锚点**：每次刷新读 `TimelineProperties`，若正在播放则 `pos = Position + (now - LastUpdatedTime)`，再把 `(pos, TickCount64)` 记为锚点；`GetPositionMs()` 用单调时钟外推，`TimelinePropertiesChanged`（拖动进度条等）会重锚。
4. 任意状态变化通过 `Changed` 事件回到 UI 线程，由 `MainWindow.OnSmtcChanged` 处理。

### 3.2 切歌防抖与歌词加载

```
OnSmtcChanged
  ├─ 无会话 / 空标题  → 取消防抖 + 清空当前歌词
  ├─ key == 已加载的歌 → 忽略
  └─ 新 key           → 启动 550ms 一次性防抖
OnDebounceTick → 防抖窗口内没有新 key → StartLyricLoadAsync
```

- 为什么防抖：网页播放器（Spotify Web 等）会先上报页面标题（如「Spotify – 已按讚的歌曲」）再上报真实歌名（实测 0.05–0.66s 内连切 10 次）。
- 加载期间**不清空旧文档**：`ComputeText` 继续用旧文档渲染上一句，加载完成再切换，避免闪「正在匹配歌词…」。
- **非歌曲内容**（`IsNonMusicContent`）：时长 < 45s、标题含 `_BiliBox`、标题为「廣告 / 广告 / Advertisement」、标题长度 ≥ 46 → 不搜索、`_nonMusic = true`、`ComputeVisible` 返回 false（静默隐藏）。

### 3.3 歌词匹配与打分

```
GetLyricsAsync(title, artist, durationMs)
  ├─ 缓存命中（30 天内）→ 直接返回（Source 追加「·缓存」）
  └─ 并行搜索：网易云（search/get + song/lyric）+ LRCLIB（search?track_name&artist_name）
        → 每个候选按 LyricMath.Score 打分 → 取前 4 逐一拉取 → 首个 >= 0.55 即采用 → 写缓存
```

打分规则（`LyricMath.Score`）：

| 维度 | 规则 | 分值 |
| --- | --- | --- |
| 歌名（归一化后） | 完全相等 / 包含 | 0.55 / 0.38 |
| 歌手 | 任一艺人命中 / 候选无歌手 / 查询无歌手 | 0.30 / 0.05 / 0.15（中性） |
| 时长 | ≤2s / ≤5s / >12s | +0.15 / +0.07 / −0.30 |
| 已有同步歌词（LRCLIB 预带） | — | +0.05 |

阈值 `0.55`：歌名精确 + 时长吻合或歌手吻合即可通过。手动搜索（`SearchAsync`）另有一套基于查询词的简单相关性排序（歌名精确 + 歌手命中优先）。

### 3.4 翻译（`tlyric`）

- 网易云候选拉取歌词时同时返回 `lrc` 与 `tlyric`，`AttachTranslations` 把译文行按**时间轴最近（≤250ms，一对一）**挂到主歌词行的 `Translation` 上。
- LRCLIB 命中的外语歌：`TryEnrichTranslationAsync` 用同一歌名 / 歌手再搜一次网易云，取打分 ≥0.55 的前 2 个候选，拉到 `tlyric` 后同样挂载并回写缓存。
- 显示（`ComputeText`）：当前行显示 2.2 秒后若该行有译文则切换显示译文，直到下一行。

### 3.5 手动纠偏与单曲延迟

- `overrides.json`：`Dictionary<SongKey, LyricDocument>`，`SongKey = "Title|Artist"`。加载时优先于自动匹配；`ReMatch` 会移除当前歌曲的手动项再强制重新匹配。
- `settings.json → SongOffsets`：`Dictionary<SongKey, int>`。`EffectiveOffset()` 有单曲项用单曲，否则用全局 `LyricOffsetMs`。设置窗口滑杆 / 托盘 ±0.5s 在「有歌在放」时写当前歌曲、没歌时写全局。

## 4. 窗口与渲染

### 4.1 窗口形态

- WPF `Window`：`WindowStyle=None`、`AllowsTransparency=True`、`Background=Transparent`、`Topmost=True`、`ShowInTaskbar=False`、`ShowActivated=False`，全屏宽、高 34 DIP。
- 扩展样式：`WS_EX_TOOLWINDOW`（不进 Alt+Tab）；锁定时加 `WS_EX_TRANSPARENT` 实现**整窗点击穿透**；解锁时去掉，仅可视图元（文字 / 背景 / 胶囊）接收鼠标。
- 每 1.8s 调一次 `SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE)` 维持置顶。
- **自由定位**：`StatusLyricView` 以 `PositionX∈[0,1]` 计算期望中心 `C = 16 + (W−32)·PositionX`；在其两侧对称取可用区域（最小 45% 宽度），短句以 C 居中，长句在区域内滚动。`TopOffset` 直接作用于窗口 `Top`（0–80 DIP）。
- **多屏与 DPI**：`WinForms.Screen.AllScreens` 取目标屏物理矩形；`MonitorFromPoint + GetDpiForMonitor` 取该屏 DPI 换算成 DIP：`Left=Bounds.Left/scale`、`Width=Bounds.Width/scale`。订阅 `SystemEvents.DisplaySettingsChanged` 自动重排。

### 4.2 状态栏歌词控件（`StatusLyricView`）

- 查询 `FormattedText`（字重由 `FontWeight` 设置映射）→ `BuildGeometry(0,0)` 缓存几何体；每帧平移绘制：先偏移阴影，再描边（`Pen` 圆角连接），最后填充。
- 宽度不足（`textWidth > TextAvail`）→ 进入 marquee：`offset = (elapsed − 1.2s) × 46 DIP/s mod (textWidth + 56)`，`PushClip` + 绝对坐标 `LinearGradientBrush` 的 `PushOpacityMask` 实现两端渐隐；`CompositionTarget.Rendering` 逐帧 `InvalidateVisual`。
- 切句：按 `_textSetTick` 计算 170ms smoothstep 淡入（`PushOpacity`）。
- 胶囊背景（`BackdropStyle == "pill"`）：在文字（或 marquee 区域）外扩 11 DIP、高为控件高度 −6 的圆角矩形，颜色为 `BackdropOpacity` 的黑色；不随切句淡入淡出。
- 全宽黑条（`BackdropStyle == "bar"`）由 `MainWindow` 的 `Backdrop` Border 绘制（整窗宽、高 34、Opacity=BackdropOpacity）。

### 4.3 交互

- **悬停胶囊**：`OnTick` 每 100ms 计算 `pill = !Locked && (Root.IsMouseOver || now < _forcePillUntil)`；显示时窗口 `Height = 34 + 50`，胶囊 `Margin.Left = clamp(C − pillW/2)` 跟随歌词位置（测量宽度时减去旧 `Margin` 避免反馈偏移）。
- **拖拽**：解锁后 `LyricView.MouseLeftButtonDown` 记录抓取偏移（`p.X − VisualCenterX`）与起始 `Top`；移动时更新 `PositionX / TopOffset` 并实时 `ApplyAppearance()`；松开时 `CommitSettings()` 落盘。
- **热键**：`RegisterHotKey` 注册 `Ctrl+Alt+L/H/P`，`HwndSource` 钩子处理 `WM_HOTKEY`；注册结果记录并展示在设置页。
- **右键菜单**：WPF `ContextMenu`（`LyricView.ContextMenu`），`Opened` 时刷新勾选 / 禁用状态。

### 4.4 显隐状态机（`ComputeVisible`）

| 条件 | 结果 |
| --- | --- |
| `!ShowLyrics` | 隐藏 |
| 演示模式 | 显示 |
| 全屏前台窗口（覆盖所在显示器，排除桌面 / 任务栏 / 本进程） | 隐藏 |
| 有会话：非歌曲内容 | 隐藏（静默） |
| 有会话：播放中 | 显示 |
| 有会话：暂停且 `AutoHideWhenIdle` | 暂停后 8 秒内显示，然后淡出 |
| 无会话且 `AutoHideWhenIdle` | 启动提示（约 5.2s）期间显示，否则隐藏 |
| 无会话且不自动隐藏 | 显示「等待音乐播放…」 |

透明度用 180ms / 320ms 的 `DoubleAnimation` 过渡。

### 4.5 低功耗

- 主循环 `DispatcherTimer`：可见或胶囊弹出时 100ms，**完全隐藏时 500ms**。
- 隐藏超过 4 秒：`GC.Collect(2, Optimized, true, true)` + `EmptyWorkingSet(GetCurrentProcess())` 释放工作集；重新可见时恢复正常。
- 滚动 / 淡入结束后 `CompositionTarget.Rendering` 自动退订，无水运行时零动画帧。

## 5. 数据文件

| 文件 | 内容 |
| --- | --- |
| `%LOCALAPPDATA%\TopLyric\settings.json` | `AppSettings`：字号 / 字重 / 字体 / 颜色 / 描边 / 背景样式与不透明度 / PositionX / TopOffset / ScreenDevice / ShowNoteIcon / AutoHideWhenIdle / HideInFullscreen / TranslationEnabled / LyricOffsetMs / SongOffsets / Locked / FirstRunDone |
| `%LOCALAPPDATA%\TopLyric\lyrics\<sha1前16位>.json` | `CacheEnvelope{ Doc, QueryTitle, QueryArtist, SavedAt }`，30 天有效 |
| `%LOCALAPPDATA%\TopLyric\overrides.json` | `Dictionary<SongKey, LyricDocument>` 手动指定歌词 |
| `%LOCALAPPDATA%\TopLyric\logs\toplyric.log` | 运行日志（>2MB 自动重建） |
| `probe.txt` / `selftest.txt` | `--probe` / `--selftest` 输出 |

## 6. 已知边界与扩展点

- 逐字（逐字时间轴）染色未做；状态栏歌词本身就是整句显示。
- 翻译只来自网易云 `tlyric`；网易云找不到同曲目时无译文。
- 歌词源目前为网易云 + LRCLIB 两个公开接口；新增来源只需在 `LyricService` 里增加一个 `SearchXxxAsync()` 返回 `List<LyricHit>` 并加入 `Task.WhenAll`。
- 单实例：命名 `Mutex "TopLyric_SingleInstance_v1"`；第二实例静默退出。
- 设置兼容：`SettingsManager.Load()` 会对缺失字段填默认值（`SongOffsets`、`FontWeight`、`BackdropStyle`）。
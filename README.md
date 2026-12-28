# 顶栏歌词 · TopLyric

> 仿魅族 Flyme「状态栏歌词」的 Windows 桌面小工具：播放音乐时把当前歌词以**单行**贴在屏幕顶部，像系统状态栏一样存在——不占任务栏、无边框、默认鼠标穿透。

[![platform](https://img.shields.io/badge/platform-Windows%2010%201809%2B-0078D4)](#)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](#)
[![license](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![version](https://img.shields.io/badge/version-v1.2.0-0FA697)](CHANGELOG.md)

## 功能亮点

- **顶部单行状态栏歌词**：`♪` + 描边文字，切句淡入，长句自动循环滚动（两端渐隐）
- **系统媒体会话（SMTC）识别**：QQ 音乐、网易云音乐、酷狗、Spotify、Chrome / Edge 网页播放器… 无需逐个适配
- **自动匹配歌词**：本地缓存 → 网易云音乐 + LRCLIB 双源 → 按「歌名 + 歌手 + 时长」打分匹配，缓存 30 天
- **不闪、不误报**：550ms 切歌防抖（网页播放器先报页面标题再报真实歌名也不会闪）；广告 / 视频 / 短音频静默隐藏
- **外语歌翻译**：自动用网易云 tlyric 补充译文，当前句显示 2.2 秒后切换译文（隔句交替）
- **歌词纠偏**：内置「搜索 / 更换歌词」窗口，手动选版本并按歌曲记住；单曲歌词延迟记忆
- **自由位置**：横向 0–100%、距顶部 0–80px；滑杆、预设、解锁后直接拖动
- **外观可调**：字号 / 字重 / 字体 / 颜色 / 描边 / 背景（无 · 全宽黑条 · 胶囊跟随文字）/ 5 套主题预设
- **手感细节**：默认穿透锁定，解锁后悬停胶囊工具条（上一首 / 播放 / 下一首 / 锁定 / 设置 / 隐藏，按播放器能力置灰）、右键菜单、全局热键
- **贴心细节**：暂停 8 秒淡出、全屏自动隐藏、多显示器、开机自启、隐藏时降频 + 释放工作集

## 截图

| 设置窗口（实时预览） | 搜索 / 更换歌词 |
| --- | --- |
| ![settings](docs/images/settings.png) | ![search](docs/images/search.png) |

## 快速开始

环境：Windows 10 1809+，[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（只运行不构建的话，有 .NET 10 桌面运行时即可）

```powershell
git clone git@github.com:ChainDora/TopLyric.git
cd TopLyric
dotnet publish TopLyric.csproj -c Release -o dist    # 生成单文件 exe：dist\TopLyric.exe
.\dist\TopLyric.exe
```

启动后屏幕顶部会提示「顶栏歌词已就绪 · 播放音乐即显示歌词」，播放任意音乐即可。

- `app.ico` 已随仓库附带；重新生成：`pwsh tools/make_icon.ps1`
- 调试构建：`dotnet build TopLyric.csproj -c Debug`
- 更多说明见 [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)

## 使用说明

| 操作 | 说明 |
| --- | --- |
| 默认状态 | 锁定（鼠标点击穿透），歌词贴在所选显示器顶部（默认居中） |
| 启动 / 空状态 | 没歌在放时，顶部先显示约 5 秒「顶栏歌词已就绪 · 播放音乐即显示歌词」 |
| `Ctrl + Alt + L` | 锁定 / 解锁。解锁后：悬停歌词出现胶囊工具条；**按住歌词拖动**调整位置；**右键歌词**打开快捷菜单 |
| `Ctrl + Alt + H` | 显示 / 隐藏歌词（被占用时设置页会标 ✗） |
| `Ctrl + Alt + P` | 播放 / 暂停当前音乐 |
| 右键托盘 ♪ 图标 | 显示歌词、锁定、演示预览、歌词延迟 ±0.5 秒、设置、搜索 / 更换歌词…、开机自启、退出 |

### 设置项

- **外观**：字号（11–30）、字重（常规 / 中等 / 加粗）、字体、文字颜色（预设 + 自定义色值）、描边（无 / 细 / 中等 / 粗）、背景（无 / 全宽黑条 / 胶囊跟随文字 + 不透明度）、5 套主题、水平位置（0–100% + 靠左 / 中左 / 居中 / 中右 / 靠右）、距顶部（0–80px）、显示屏幕、♪ 图标开关
- **行为**：无播放时自动隐藏、全屏应用自动隐藏、歌词延迟（当前歌曲单独记忆 / 全局默认，±3 秒）、开机自启
- **歌词**：搜索 / 更换歌词、重新匹配、外语歌翻译开关、清除歌词缓存、状态与缓存统计
- 所有修改实时生效，带实时预览

### 常用路径

| 内容 | 路径 |
| --- | --- |
| 设置 | `%LOCALAPPDATA%\TopLyric\settings.json` |
| 歌词缓存（30 天） | `%LOCALAPPDATA%\TopLyric\lyrics\` |
| 手动指定歌词 | `%LOCALAPPDATA%\TopLyric\overrides.json` |
| 日志 | `%LOCALAPPDATA%\TopLyric\logs\toplyric.log` |
| 开机自启 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `TopLyric` 值 |

### 命令行参数

| 参数 | 作用 |
| --- | --- |
| `--demo` | 演示模式（内置虚构歌词，不播歌也能看效果） |
| `--settings` | 启动时直接打开设置窗口 |
| `--search` | 启动时直接打开「搜索 / 更换歌词」窗口 |
| `--probe` | 把当前所有 SMTC 媒体会话写入 `probe.txt` 后退出（诊断） |
| `--selftest` | 自测歌词匹配 / 翻译补充 / 手动搜索，写入 `selftest.txt` 后退出 |

## 工作原理

```
SMTC（正在播什么 + 播到哪）
    → 550ms 防抖 → 非歌曲内容过滤
    → 缓存 → 网易云 + LRCLIB 搜索 → 打分选最优 → LRC 解析 → 翻译补充
    → 自绘控件把当前句渲染到置顶透明窗口（可点击穿透）
```

- 窗口：WPF 无边框透明置顶窗口 + `WS_EX_TRANSPARENT`（穿透锁）/ `WS_EX_TOOLWINDOW`
- 同步：SMTC 给位置锚点，本地单调时钟外推，轮询 / 事件重锚
- 渲染：`FormattedText.BuildGeometry` 描边 + 阴影；超出可用宽度循环滚动；`CompositionTarget.Rendering` 驱动

架构细节见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)；开发历程与设计取舍见 [docs/DEVLOG.md](docs/DEVLOG.md)。

## 项目结构

```
TopLyric/
├─ MainWindow.xaml(.cs)          # 顶部歌词条窗口：热键、防抖、歌词调度、拖拽、菜单、多屏
├─ SettingsWindow.xaml(.cs)      # 设置窗口（Flyme 风格 + 实时预览）
├─ LyricSearchWindow.xaml(.cs)   # 搜索 / 更换歌词
├─ Controls/StatusLyricView.cs   # 单行歌词自绘控件（描边、滚动、淡入、胶囊背景）
├─ Models/                       # LyricDocument / LrcParser
├─ Services/
│  ├─ SmtcService.cs             # Windows 媒体会话（WinRT Windows.Media.Control）
│  ├─ LyricService.cs            # 网易云 + LRCLIB 搜索、匹配、翻译、缓存
│  ├─ LyricMath.cs               # 歌名/歌手归一化与打分
│  ├─ TrayIconManager.cs         # 托盘图标与菜单
│  ├─ AppSettings.cs / AppPaths.cs / Native.cs
├─ tools/make_icon.ps1           # 生成 app.ico
└─ docs/                         # 架构 / 开发 / 开发历程文档（ARCHITECTURE · DEVELOPMENT · DEVLOG）
```

## 常见问题

- **打开后屏幕没有歌词？** 播放音乐即出现；没在播放时顶部提示约 5 秒后淡出，托盘 ♪ 图标常驻。设置窗口的「歌词」卡片能看到当前状态。
- **歌词对不上 / 慢半拍？** 设置 → 行为 → 歌词延迟（对当前歌曲单独生效并记住）；或点「搜索 / 更换歌词…」换一版；「重新匹配」会清掉手动指定。
- **看视频 / 打游戏会被挡吗？** 全屏应用自动隐藏（可在设置里关）；广告、BiliBox 视频等非歌曲内容会自动静默。
- **歌词从哪来？** 网易云音乐与 LRCLIB 的公开接口，仅本地展示并缓存 30 天。

## 声明

- 灵感来自魅族 Flyme 的「状态栏歌词」。
- 歌词数据来自网易云音乐与 LRCLIB 的公开接口，版权归原作者及平台所有，本项目仅做本地个人展示用途。

## License

[MIT](LICENSE) © 2026 ChainDora

---

### English summary

**TopLyric** is a tiny Windows widget that pins a single-line "status bar lyric" to the top of your screen, inspired by Meizu Flyme. It reads what's playing via Windows SMTC (QQ Music, NetEase Cloud Music, Kugou, Spotify, Chrome/Edge web players…), auto-matches time-synced lyrics from NetEase Cloud Music and LRCLIB, enriches foreign songs with translations, and stays click-through by default. Built with C# / .NET 10 / WPF.
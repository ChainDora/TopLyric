# 开发指南 · Development

## 环境要求

- Windows 10 1809+（使用 WinRT `Windows.Media.Control` 的 SMTC）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（`net10.0-windows10.0.19041.0`）
- 无需 Visual Studio；命令行即可构建

## 构建与发布

```powershell
# 在仓库根目录
dotnet build TopLyric.csproj -c Debug

# 发布单文件 exe（框架依赖，需要目标机器有 .NET 10 桌面运行时）
dotnet publish TopLyric.csproj -c Release -o dist
# 输出：dist\TopLyric.exe
```

> `app.ico` 已随仓库附带；如需重新生成：`pwsh tools/make_icon.ps1`。
> 若想发布「自带运行时」的版本，可在 publish 时加 `-p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true`（体积会大很多）。

## 项目结构速览

| 路径 | 说明 |
| --- | --- |
| `MainWindow.xaml(.cs)` | 顶部歌词条窗口：已载入 / 调度 / 防抖 / 拖拽 / 右键菜单 / 多屏 / 低功耗 |
| `Controls/StatusLyricView.cs` | 歌词自绘控件（描边、滚动、淡入、胶囊背景） |
| `SettingsWindow.xaml(.cs)` | 设置界面（实时预览） |
| `LyricSearchWindow.xaml(.cs)` | 搜索 / 更换歌词 |
| `Services/SmtcService.cs` | SMTC 会话读取与进度锚点 |
| `Services/LyricService.cs` / `LyricMath.cs` | 歌词搜索、打分、翻译、缓存 |
| `Models/LrcParser.cs` / `LyricModels.cs` | LRC 解析与数据模型 |
| `Services/TrayIconManager.cs` | 托盘图标与菜单 |
| `Services/Native.cs` | P/Invoke（窗口样式、热键、显示器 DPI、EmptyWorkingSet 等） |

更详细的模块关系与数据流见 [ARCHITECTURE.md](ARCHITECTURE.md)。

## 调试辅助

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--demo` | 演示模式：顶部滚动内置虚构歌词（含一条超长英文句测试滚动） |
| `--settings` | 启动后直接打开设置窗口 |
| `--search` | 启动后直接打开「搜索 / 更换歌词」窗口 |
| `--probe` | 把当前所有 SMTC 媒体会话写到 `%LOCALAPPDATA%\TopLyric\probe.txt` 后退出 |
| `--selftest` | 跑一遍「自动匹配外语歌 → 翻译补充 → 手动搜索 → 解析候选」，结果写 `%LOCALAPPDATA%\TopLyric\selftest.txt` 后退出 |

```powershell
# 示例：查看某个播放器有没有暴露 SMTC 会话
.\dist\TopLyric.exe --probe; Get-Content "$env:LOCALAPPDATA\TopLyric\probe.txt"
```

### 日志

运行日志在 `%LOCALAPPDATA%\TopLyric\logs\toplyric.log`，关键事件都有记录：

- `热键注册: Ctrl+Alt+L=True ...`
- `SMTC: 会话切换 → Chrome`
- `切歌: 歌名 - 歌手 dur=...ms app=Chrome`
- `歌词命中 [LRCLIB] ... score=1.05 lines=48 trans=False`
- `非歌曲内容（广告 / 视频 / 短音频），不搜索歌词、不显示`
- `已补充翻译` / `手动选定歌词: ...`

### 数据与重置

| 内容 | 路径 |
| --- | --- |
| 设置 | `%LOCALAPPDATA%\TopLyric\settings.json` |
| 歌词缓存 | `%LOCALAPPDATA%\TopLyric\lyrics\` |
| 手动指定歌词 | `%LOCALAPPDATA%\TopLyric\overrides.json` |

想恢复出厂状态：退出程序后删除 `%LOCALAPPDATA%\TopLyric` 目录即可。

## 代码约定

- **隐式 using 关闭**（`ImplicitUsings=disable`）：每个文件显式写 `using`；WPF 与 WinForms 共存，WinForms 统一用 `using WinForms = System.Windows.Forms;` 别名。
- **线程模型**：`SmtcService` 构造时捕获 `Dispatcher`，所有事件 / 轮询都在 UI 线程；网络请求 `async/await` 回到 UI 上下文。
- **设置流转**：改设置 → 修改 `AppSettings` → `MainWindow.CommitSettings()`（应用外观 / 锁样式 + 保存 + 同步设置窗口）。
  设置窗口内部调用 `CommitSettings(false)` 避免回写控件造成抖动。
- **歌词状态字段**（`MainWindow`）：
  - `_doc` / `_docSongKey`：当前已加载的歌词与对应 `SongKey`
  - `_pendingSongKey` + `_debounce`（550ms）：防抖中的候选歌曲
  - `_loading` / `_loadStartedTick`：加载中状态
  - `_nonMusic`：当前播放是非歌曲内容（静默）
- **UI 风格**：设置窗口用 `#F3F5F7` 背景 + 白卡片圆角 14 + 强调色 `#0FA697`，与主界面“Flyme 风”一致。

## 手动测试清单（改动后建议过一遍）

1. `--demo`：短句居中、长句滚动（两端渐隐）、切句淡入
2. 实际播放音乐：歌词跟随；切歌 550ms 防抖后命中；缓存命中秒开
3. `Ctrl+Alt+L` 解锁：悬停出胶囊（位置跟随）、拖拽移动、右键菜单；点锁定回到穿透
4. 设置窗口：字号 / 字重 / 颜色 / 描边 / 背景（全宽 / 胶囊）/ 主题 / 水平位置 / 距顶部 / 屏幕 / 翻译开关实时生效
5. 「搜索 / 更换歌词…」：预填当前歌、候选列表、使用后立即生效并记住；「恢复自动匹配」
6. 歌词延迟：有歌时调 → 标注「当前歌曲单独记忆」；无歌时调 → 全局默认
7. 全屏应用（游戏 / 视频）时自动隐藏；暂停 8 秒后淡出；广告 / 视频内容不显示
8. `--selftest` 输出正常（自动匹配 + 翻译 + 搜索）
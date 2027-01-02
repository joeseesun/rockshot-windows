# Rockshot for Windows

截图与剪贴板合一的 Windows 小工具。它是 [Rockshot for macOS](https://github.com/joeseesun/rockshot) 的 Windows 版，功能和数据格式与 Mac 版一致。

A screenshot tool and clipboard history in one small Windows app. It is the Windows edition of [Rockshot for macOS](https://github.com/joeseesun/rockshot), with the same features and data format.

> **v0.6.15 修复更新 · Bug fix**：修复亮色桌面下开启区域截图时选区遮罩先黑闪一帧的问题——DWM 可用时在首帧 `ContentRendered` 前暂隐遮罩窗口，所有显示器就绪后再启用输入并激活光标所在屏，同时补齐 `Esc` 与 2 秒首帧超时取消保护（感谢 [@Oxidane-bot](https://github.com/Oxidane-bot) 提交 [#9](https://github.com/joeseesun/rockshot-windows/pull/9)，关闭 [#8](https://github.com/joeseesun/rockshot-windows/issues/8)）。Fixed the brief black flash when opening the area selection overlay on bright desktops by using `DWMWA_CLOAK` until each overlay's first `ContentRendered`, enabling input and activating the cursor monitor once ready, with `Esc` and 2s timeout cancellation (thanks [@Oxidane-bot](https://github.com/Oxidane-bot), [#9](https://github.com/joeseesun/rockshot-windows/pull/9), closes [#8](https://github.com/joeseesun/rockshot-windows/issues/8)).

## 功能 · Features

| 功能 | 说明 |
|---|---|
| 区域 / 全屏 / 窗口截图 | 多显示器、混合 DPI；默认即时冻结屏幕实现所见即所截（弹层、菜单、动态视频帧轻松锁定）；底部居中磨砂模式切换胶囊（`区域` / `窗口 A` / `重冻 F`），支持 `A` 或拖拽前 `Space` 一键切换区域/窗口模式、按 `F` 就地重新抓取当前帧；**无闪烁全屏双对比连续光学引导线**、手术刀级黑外框白内芯镂空靶环准星与**无色相亮度自适应 8× 像素放大镜**；可重复上次区域、延时截图 |
| 滚动长截图 | 框选区域后自动开滚并拼接，吸顶栏只留一份；高对比深色胶囊 HUD 实时显示拼接高度，分组提供 `[自动滚动/暂停] \| [取消] [完成并标注] [完成]`，安全内点自动滚动无需手动挪鼠标 |
| 零翻车录屏 | MP4（可录系统声音与麦克风）或 GIF；录前实时麦克风电平、5 秒静音提醒、可选倒数、一键重录、录制期自动隐藏桌面图标；录完自动复制文件 |
| 快速访问卡片 | 截图后在角落出现：复制、保存、编辑、贴图、一键翻译、删除，可直接拖进聊天软件 |
| 标注编辑器 | 自适应紧凑开窗与默认折叠侧栏；矩形、椭圆、箭头、直线、画笔、荧光笔、文字、序号、模糊、聚光、裁剪、美化引擎 2.0（渐变/8 套纹理/壁纸+模糊压暗/纯色且记住上次非白背景色、5 套光影遮罩、8 种画布比例、同心 Inset 圆角、窗口顶栏、环境染色投影）；选中边框四角与全长四边呈现微信式 8 向缩放指针，**文本框支持四边自由调整换行宽度与最小高度**（单行矮框不误触角柄）；**鼠标滚轮双层调参**（直滚调线宽/圆角/马赛克/字号/缩放，按住 `Alt` 或横向滚轮调圆角/旋转，带光标轻 HUD 与 `config.toml` `scroll_wheel_adjust_enabled`）；放大镜、测量、印章贴纸、水印；亮度对比度与滤镜；Mockup 3D 倾斜；支持一键「拼接剪贴板图片」；Snipaste/微信风格快捷复制（无选中对象 `Ctrl+C` 复制成图并即时反馈，空闲态 `Enter`/`Ctrl+Enter` 一键复制成图并关闭）；撤销重做 |
| 拼图工作室 | 默认快捷键 `Ctrl+Alt+Shift+B`；多图拼接、前后对比、Bento 拼图、步骤流程与长图智能切片；内置「从剪贴板与截图历史选图」画廊弹窗，支持拖入本地文件或剪贴板位图 |
| 截图翻译与全生态模型（`Ctrl+Shift+1`） | 统一可折叠双栏对照悬浮窗（左侧支持滚轮缩放原图预览与底部对齐缩放栏、顶栏一键收起/展开并持久化记住状态；右侧 Bob 式多服务并列卡片独立滚动绝不溢出、框选松手 0ms 即刻弹出识别中卡片再无缝译出、`Ctrl+P` 钉住置顶、`Ctrl+R` 重截、`Ctrl+Enter` 复制并关闭）；默认中英自动双向互译，支持 PDF 断行合并（`Ctrl+Shift+J`）、自然神经语音朗读译文；自定义大模型接口内置提示词防泄露加固与自动兜底重试；开箱免 Key 可用，内置 38 套云端与本机免 Key 预设（Ollama / Magpie / LM Studio / MLX / vLLM 实时探测、TokenDance/OpenRouter 一键网页授权、Codex/ChatGPT 账号登录） |
| 自动打码 | 一键找出邮箱、手机号、银行卡、身份证、IP、密码与 API 令牌，以及人脸，全部模糊，一步撤销 |
| 超级钉图与右侧暂存架 | 置顶浮窗，滚轮缩放低至 `5%`（≥300% 像素网格）、调整透明度；悬停顶部出现**专属移动控制条**（中间握把一键拖窗不误触）并随窗体尺寸自动在全功能 / 紧凑 / 微缩三档响应式缩简；`B` 边框美化开关（默认关记住选择）、`O` 即时识别文字复制、`T` 一键翻译；按 `E` 或拖至右缘收纳进右侧统一堆叠暂存架（`1/2/3` 顺序多选、原生批量拖出外部应用、一键拼图/标注） |
| 文字识别 OCR | 支持在设置中选择「直接复制」（默认）或「打开可编辑结果窗」（可选是否同时自动复制，框选松手按住 `Alt` 单次临时反转）；与截图翻译共享可折叠左侧原图双栏对照窗，支持 0ms 识别骨架态、局部改字、合并换行（`Ctrl+Shift+J`）、还原原文、选区优先复制（`Ctrl+Enter`）、内置表格/代码/链接动作胶囊与 `Ctrl+T` 带原图一键原地切换翻译窗；自动识别二维码；表格粘到 Excel/WPS/飞书即为表格，代码去行号保缩进 |
| 取色 | 带像素网格与色块的放大镜，点一下复制 HEX |
| 剪贴板历史与粘贴栈 | 文本、链接、代码、颜色、图片、文件与截图自动分类；支持为**截图历史条目**完整编辑标签并按标签侧栏或 `#标签` 筛选；连续粘贴栈胶囊（FIFO/LIFO 顺序连续 `Ctrl+V`）；智能斜杠搜索（`/shot` `/img` `/code` `/link` `/color` `/fav` `/today` `app:` `>1000` `wide` `tall`）；`Ctrl+1..9` 快速粘贴；文本转换 |
| 剪贴板防膨胀护栏与隐私 | 支持全量 / 轻量 / 仅收集三种入库模式、单条与总磁盘配额上限、自动剥离微信/Office 伴随冗余位图、按应用黑白名单或仅屏蔽图片、30 分钟定时暂停；尊重密码管理器「不记录」标记，数据只在本机 |
| 自动更新 | 后台下载新版本，点击通知重启安装 |

| Feature | Notes |
|---|---|
| Area / fullscreen / window capture | Multi-monitor and mixed DPI; freezes the screen on trigger for WYSIWYG capture of transient popovers and video frames; bottom-center frosted mode pill (`Region` / `Window A` / `Refreeze F`) with `A` or pre-drag `Space` region/window toggle and `F` in-place screen re-freeze; **shimmer-free continuous dual-contrast full-screen hairlines**, surgical dual-stroke hollow reticle, and **achromatic luminance-adaptive 8× pixel loupe**; repeat last area, delayed capture |
| Scrolling capture | Auto-starts scrolling right after region selection, keeping sticky headers once; high-contrast dark capsule HUD with live height readout and grouped `[Auto Scroll / Pause] \| [Cancel] [Finish & Annotate] [Done]`, targeting a safe interior point without manual mouse repositioning |
| Screen recording with guardrails | MP4 with system audio and microphone, or GIF; live pre-record mic meter, 5s mute alert, optional countdown, 1-click redo, auto-hide desktop icons; file copied when done |
| Quick Access card | Copy, save, edit, pin, translate, delete, or drag the shot straight into another app |
| Annotation editor | Adaptive compact editor sizing; shapes, arrows, pen, highlighter, text (4-edge width wrapping & min-height resize), counters, blur, spotlight, crop, Backdrop Studio 2.0 (gradients, 8 procedural patterns, wallpaper fill/fit/tile + blur/dim, remembered non-white solids, 5 lighting overlays, 8 aspect ratios, concentric inset corners, window chrome, ambient tinted shadow); WeChat-style corner and full-border 8-way resize cursors; **dual-layer mouse-wheel parameter adjustment** (direct scroll for stroke/radius/blur/size/zoom, `Alt`/horizontal scroll for corner radius/rotation with cursor HUD & `annotate.scroll_wheel_adjust_enabled`); magnifier, measure, stamps, watermark; adjustments and filters; 3D mockup; combine images from clipboard history; Snipaste/WeChat copy shortcuts (`Ctrl+C` copies composite image with instant feedback when idle, `Enter` / `Ctrl+Enter` copies composite image and closes); undo/redo |
| Composer (`Ctrl+Alt+Shift+B`) | Stitch images, before/after, bento layouts, step flows, and smart long-image slicing; built-in Clipboard & Capture History image gallery picker + file & bitmap drag-and-drop |
| Bob-style Screenshot Translation & 38 Model Presets (`Ctrl+Shift+1`) | Unified collapsible dual-pane comparison window (zoomable left screenshot preview + aligned bottom zoom bar, persisted top-bar image toggle, clean scrolling right multi-service cards with 0ms instant recognizing state, `Ctrl+P` pin, `Ctrl+R` re-snip, `Ctrl+Enter` copy & close) with automatic Primary ⇄ Secondary bidirectional pair, PDF hard-wrap merger (`Ctrl+Shift+J`), neural TTS, and hardened custom-API prompt-leak detection + automatic recovery retry; works zero-key out of the box plus 38 built-in cloud & live-probed local presets (`Ollama`, `Magpie`, `LM Studio`, `MLX`, `vLLM`) and browser OAuth sign-in |
| Auto redact | Finds emails, phone numbers, card numbers, national IDs, IPs, passwords, API tokens and faces, and blurs them in one undoable step |
| Super Pin & Right-Edge Pin Shelf | Always-on-top reference window with `5%–400%` zoom (`≥300%` pixel grid), opacity, hover top **Move Control Bar** with 3-tier responsive controls (`Full` / `Compact` / `Micro`), `B` border beautify toggle (default off, persisted), `O` instant OCR copy, `T` instant translate, and `E` / right-edge magnetic Pin Shelf (ordered `1/2/3` multi-select, native batch drag-out, one-click Bento/Annotate) |
| OCR | Configurable delivery in Settings: **Direct Copy** (default) or **Editable Result Window** (optional auto-copy; hold `Alt` on release to flip once) sharing the unified collapsible dual-pane screenshot preview, with 0ms recognizing state, local edits, line-break merging (`Ctrl+Shift+J`), selection-aware copy (`Ctrl+Enter`), in-card table/code/link pills, and `Ctrl+T` in-place handoff (text + screenshot) to the translation comparison window; QR decoding, Excel/Markdown tables, and line-number-stripped code |
| Color picker | Pixel-grid loupe with color swatch; click to copy HEX |
| Clipboard history & Paste Stack | Auto-categorized items with full tag editing & tag filtering for both clipboard clips and screenshot captures (`#tag` & sidebar tag filters), sequential `Ctrl+V` Paste Stack capsule (FIFO/LIFO), smart slash tokens (`/shot`, `/img`, `/code`, `/link`, `/color`, `/fav`, `/today`, `app:`, `>1000`, `wide`, `tall`), `Ctrl+1..9` quick paste, text transforms |
| Capture guardrails & privacy | All / Light / Collect-only capture modes, item & storage MB quotas, automatic companion-bitmap deduplication, per-app allow/exclude or image-only filter, 30-min timed pause; honors password-manager flags, 100% local |
| Auto update | Downloads in the background, installs on restart |

## 默认快捷键 · Default shortcuts

| 动作 Action | 快捷键 Shortcut |
|---|---|
| 截取区域 Capture area | `Ctrl+Shift+4` |
| 截取全屏 Capture fullscreen | `Ctrl+Shift+3` |
| 截取当前窗口 Capture window | `Ctrl+Shift+9` |
| 重复上次区域 Repeat last area | `Ctrl+Alt+Shift+4` |
| 识别文字 Capture text | `Ctrl+Shift+2` |
| 剪贴板历史 Clipboard history | `Ctrl+Shift+V` |
| 标注剪贴板图片 Annotate | `Ctrl+Shift+A` |
| 拼图对比工作室 Bento Studio | `Ctrl+Alt+Shift+B` |
| 滚动长截图 Scrolling capture | `Ctrl+Shift+6` |
| 录屏（再按一次停止）Record (press again to stop) | `Ctrl+Shift+5` |
| 截图翻译 Translate | `Ctrl+Shift+1` |

都可以在设置里改。快捷键被其他程序占用时，Rockshot 会提示。
All shortcuts can be changed in Settings. Rockshot tells you when another app already uses one.

## 安装 · Install

从 [Releases](https://github.com/joeseesun/rockshot-windows/releases) 下载 `ai.qiaomu.rockshot-win-Setup.exe` 并运行。需要 Windows 10 1809 或更新版本，64 位。

Download `ai.qiaomu.rockshot-win-Setup.exe` from [Releases](https://github.com/joeseesun/rockshot-windows/releases) and run it. Requires 64-bit Windows 10 1809 or later.

> 安装包暂未签名，Windows SmartScreen 会提示「未知发布者」，点「更多信息 → 仍要运行」即可。
> The installer is not code-signed yet. In the SmartScreen prompt choose "More info → Run anyway".

## 数据位置 · Data

| 内容 | 路径 |
|---|---|
| 资料库、剪贴载荷、日志 | `%LOCALAPPDATA%\Rockshot` |
| 配置文件（与 Mac 版同格式） | `%USERPROFILE%\.config\rockshot\config.toml` |
| 截图默认保存位置 | `图片\Rockshot` |

卸载不会删除这些数据。Uninstalling keeps this data.

## 命令行与链接 · Command line and links

`rockshot://` 链接与 Mac 版通用，可以放进快捷方式、脚本或网页。The same `rockshot://` links work on both platforms.

```bash
Rockshot.exe capture area
```

```bash
Rockshot.exe open combine --file a.png --file b.png
```

```bash
Rockshot.exe capture fullscreen -o shot.png
```

| 链接 Link | 动作 Action |
|---|---|
| `rockshot://capture/area` · `fullscreen` · `window` · `scrolling` · `ocr` · `translate` | 截图 Capture |
| `rockshot://record/screen` | 录屏 Record |
| `rockshot://open/combine` · `bento` · `slicer`（可带 `?file=`） | 拼图工作室 Composer |
| `rockshot://tools/measure` · `pick-color` | 屏幕标尺、取色 Ruler, color picker |
| `rockshot://settings/capture` | 打开设置 Settings |

## 开发 · Development

```bash
dotnet test tests/Rockshot.Core.Tests
```

```bash
dotnet publish src/Rockshot.App -c Release -r win-x64 --self-contained -o publish
```

- `src/Rockshot.Core`：纯逻辑，跨平台，有单测。Platform-independent logic with tests.
- `src/Rockshot.App`：WPF 界面与 Windows 系统集成。WPF UI and Windows integration.
- `Rockshot.exe --selftest <dir>`：真机自检，把每个窗口截图和 `results.json` 写到目录里。CI 每次都跑并上传结果。Runs an end-to-end self-test and writes screenshots plus `results.json`.
- 打 `v*` 标签后，`release.yml` 用 Velopack 打包并发布到 Releases。Tagging `v*` builds and publishes a release with Velopack.

## 许可 · License

BSD-3-Clause. 第三方许可见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

# Rockshot.App/
> L2 | 父级: /CLAUDE.md

WPF 应用层，net10.0-windows10.0.19041.0（Windows.Media.Ocr 需要）。进程常驻托盘，没有主窗口。
数据流：快捷键/托盘 → AppController → CaptureService 冻结屏幕并选区 → PostCaptureHandler 保存、复制、入历史
→ QuickAccess 卡片 / 标注窗口。剪贴板：ClipboardMonitor 收到变更 → ClipboardReader 读取 → ClipLibrary 入库 → 面板刷新。
坐标约定：截图与选区一律用虚拟桌面的物理像素；每个显示器一个覆盖窗，用 SetWindowPos 按物理像素摆放。

成员清单
Program.cs: 进程入口；Velopack 钩子（卸载时注销开机启动与 rockshot://）→ 无界面命令（capture -o、version、help）→ 单实例（Mutex + 命名管道转发参数）→ App；--selftest 隔离数据目录
App.xaml: 全局样式 Rs.*（按钮、开关、侧栏行、条目行），选中态用色块，不用侧边竖条
App.xaml.cs: WPF 生命周期，装配 AppServices 与 AppController，自检模式下跑 SelfTest 后退出
Shell/AppServices.cs: 组合根，唯一的配置、资料库、监听器、快捷键实例；SaveConfig 写盘并重新应用快捷键与开机启动；AppInfo 版本与仓库地址
Shell/AppController.cs: 总调度，把快捷键、托盘命令、第二实例参数、rockshot:// 链接分派到截图、滚动截图、录屏、OCR（按 [capture.ocr] 与 Alt 裁决静默快复制或可编辑结果窗，并支持原地接力翻译）、翻译、取色、面板、标注
Shell/MessageWindow.cs: 隐藏消息窗口，承接 WM_HOTKEY 与 WM_CLIPBOARDUPDATE
Shell/HotkeyManager.cs: RegisterHotKey 全局快捷键，返回冲突列表；录入时可暂停；VirtualKeys 键名映射
Shell/TrayIcon.cs: WinForms NotifyIcon 托盘菜单（含滚动截图、录屏、翻译、拼图工作室）与气泡通知（点击回调）
Shell/SystemIntegration.cs: 开机启动与 rockshot:// 协议的注册表项（都指向 Velopack 启动器）、系统深浅色读取
Capture/ScreenGrabber.cs: 一次 BitBlt 冻结全部显示器，可画入光标；GrabRegion 逐帧抓一块（滚动截图与录屏）；显示器枚举与矩形工具
Capture/WindowFinder.cs: 按 Z 序列出可截窗口（DWM 真实边界，跳过隐身与系统窗口），前台窗口
Capture/SelectionOverlay.cs: 每显示器一个覆盖窗的选区会话，悬停吸附窗口，双层高对比十字虚线，支持 C 复制色值、X 切换 HEX/RGB、Space 拖动平移选区与 T 直接钉图，区域/文字/取色三种模式
Capture/SelectionMagnifier.cs: 选区放大镜控件（17×17 像素 8× 放大、中性灰网格、亮度自适应空心中心框、坐标/HEX/RGB 与快捷键提示）
Capture/CountdownWindow.cs: 延时截图倒计时，Esc 取消
Capture/CaptureService.cs: 区域、全屏、窗口、重复区域、延时、选文字、取色；选区期间隐藏自家浮层
Capture/ImageCodec.cs: PNG/JPEG 用 WPF 编码，WebP 用 SkiaSharp；解码、缩略图、像素格式规范化
Capture/ScrollingCapture.cs: 滚动长截图会话：安全内点自动滚动与暂停切换、高对比深色胶囊 HUD（实时高度 + [自动滚动/暂停] | [取消] [完成并标注] [完成]），支持手动补滚与完成即标注
Capture/FloatingBar.cs: 滚动截图、录屏与粘贴栈共用的高对比深色胶囊控制条（状态点、状态文字、电平表、零抖动分组按钮与分割线、可点的提醒行），不抢焦点、排除截屏，摆在区域外侧或屏幕底部
Capture/PostCaptureHandler.cs: 截图后续：快门声、按模板命名保存或放临时目录、复制、入历史、请求快速访问或标注
Clipboard/ClipboardIO.cs: 读取剪贴板为 ClipboardSnapshot（尊重排除格式与来源过滤规则）；写入（含表格 TSV+CF_HTML）并用序号区分抑制回写与主动入库
Clipboard/ClipboardMonitor.cs: AddClipboardFormatListener + 120 ms 去抖；支持暂停、30 分钟定时自动恢复、忽略下一次与 ClipboardCapturePolicy 准入过滤
Clipboard/ClipLibrary.cs: 资料库的应用侧门面：入库、按条数/天数/磁盘配额修剪、仅清理复制图片、截图历史、复制、粘贴（Paster 恢复焦点后 SendInput Ctrl+V）、图片 OCR 补全
Clipboard/ClipboardPanelViewModel.cs: 面板状态：侧栏分类与标签计数、智能搜索与斜杠建议、按天分组、缩略图懒加载、预览
Clipboard/PasteQueueService.cs: 连续粘贴栈的应用层：Core 状态机接真实剪贴板、低级键盘钩子（只认用户手按的 Ctrl+V）与屏幕底部胶囊
Clipboard/ClipboardPanel.xaml(.cs): 三栏面板（侧栏、条目、详情），键盘操作，Ctrl+1..9 快速粘贴，Ctrl+T 与右键翻译文本或图片条目，右键菜单（含来源应用就地拉黑与仅屏蔽图片）与文本转换
QuickAccess/QuickAccessManager.cs: 截图后右下角卡片栈，位置与自动关闭由配置决定；IQuickAccessActions（含翻译入口）由控制器实现
QuickAccess/QuickAccessCard.cs: 单张卡片：缩略图、悬停按钮（含复制、翻译、保存/定位、标注、贴图、删除）、拖出文件、悬停暂停计时
Recording/RecordingController.cs: 录屏界面流程：框选 → 录前浮条（MP4/GIF、系统声音、麦克风实时电平）→ 可关的倒数 → 计时、暂停、重录、删除（长片段两次确认）、停止，5 秒静音提醒 → 保存并复制文件、通知；浮条关闭联动取消，DesktopIcons 录制期间隐藏桌面图标并在退出/异常时兜底恢复
Recording/MicProbe.cs: 录前麦克风电平探针，只测不录，后台线程停机释放
Recording/ScreenRecorder.cs: 录屏引擎：可暂停的录制时钟，先启动 AudioMixer 再启编码器，停录前保底交付 1 帧，收尾有界超时防挂死，失败清理残缺文件并在后台释放音频
Recording/Mp4Writer.cs: MediaStreamSource + MediaTranscoder 编 H.264/AAC；音视频独立单消费者串行通道交付样本，不设 IsLive，声明输入帧率与像素宽高比，时间线归零非重叠，硬件 MFT 准备/启动期（45 帧窗口并同步缓存首段音频）故障自动回退软件编码（2K/4K 等比夹紧至 ≤2048）
Recording/AudioMixer.cs: NAudio WASAPI 系统声音（loopback）与麦克风，各自重采样到 48 kHz 立体声后相加，缺数据补静音；上报麦克风电平；AudioSamples 样本解码与 RMS
Recording/RegionFrame.cs: 录制区域外圈虚线框，鼠标穿透、排除截屏
Translate/TranslationService.cs: 翻译与模型探测网络层：支持 TranslateWithEngineAsync 多服务并发与 64 条 LRU 缓存；Google gtx 直连失败按 280 字句界无损走中转、Index-Translate 35B、OpenAI 兼容 Chat 与 Anthropic 原生 /v1/messages（含 OpenCode 会话头、Magpie 本机免 Key、凭据管理器与环境变量 Key 回退）；oauth: 账号凭据改走 Codex / ChatGPT Responses SSE 与账号模型目录；DiscoverModelsAsync 与 1.2s 本机存活探测
Translate/TranslationOAuthService.cs: 浏览器一键授权 I/O 壳层：TcpListener 环回监听（TokenDance / OpenRouter 临时端口，Codex / ChatGPT 固定 1455），取消即 Stop 释放端口，非回调路径回 404；唤起浏览器、HTTP 令牌交换；SemaphoreSlim 互斥刷新临期 3 分钟的 oauth: 凭据并回写凭据库
Translate/TranslationCard.cs: Bob 式双栏对照悬浮翻译窗：可折叠左侧原图缩放预览（持久化记住偏好）、钉住常驻（Ctrl+P）/失焦即走、重新截图（Ctrl+R）、多服务并列卡片独立滚动、译文自然语音朗读、展开原文编辑/合并换行（Ctrl+Shift+J）/抽屉内朗读、会话级目标语言切换与全局互译对菜单、同语种目标引导横幅、Ctrl+Enter 复制首条译文并关闭；支持从 OCR 结果窗带原图原地接力打开
Translate/ComparisonImagePane.cs: OCR 与截图翻译共用的左侧可缩放原图预览区（Ctrl+滚轮缩放、拖拽平移、双击切换适应/100%、底栏像素尺寸与缩放控制并与右侧页脚对齐）
Translate/TranslationCardChrome.cs: 悬浮翻译窗的视觉配件：单服务结果卡片视图（含朗读/复制）、会话目标与默认互译对浮层菜单、同语种目标引导胶囊横幅、零悬停抖动按钮构造器
Translate/TranslationSpeechPlayer.cs: 自然神经语音朗读器：按句分片请求并缓存 Google Neural TTS MP3 经 WPF MediaPlayer 播放，离线或受阻回退本机 SpeechSynthesizer，关窗自动停止
Composer/ComposerRenderer.cs: 拼图工作室像素层：拼接条带、Bento 卡片（阴影、角标、步骤箭头、前后分割线）、长图切页（渐变框与页码）、切片用灰度行
Composer/ComposerWindow.cs: 拼图工作室窗口：拼接、对比与拼图、长图切片三模式；图片可添加、粘贴、拖入、排序；复制、保存、导出全部页、在编辑器中打开
Pin/PinWindow.cs: 超级钉图：滚轮缩放（顶到工作区后窗口内放大、中键平移）、≥300% 像素网格、T 识别文字并在旁弹出 Bob 式悬浮翻译窗（不改原图）、[ ] 透明度、E 或拖到边缘收纳至暂存架、O 识别文字复制、B 边框美化
Pin/PinChrome.cs: 钉图视觉配件：像素网格层、顶部 HUD 胶囊、穿透模式解锁药丸
Pin/PinEdgeTab.cs: 钉图折叠到屏幕边缘的细条，悬停探出缩略图，点击展开
Annotate/AnnotateDocument.cs: 标注模型：框、线与带反差描边箭头、画笔与荧光笔、多行富样式文字（字体/字号/粗体/背景胶囊/换行宽）、原位改字补丁 PatchAnnotation、序号、模糊、聚光、裁剪、Backdrop Studio 2.0 布局计算与边缘采样缓存、底图调整（按参数缓存调整后的底图，进撤销快照）
Annotate/AnnotateExtras.cs: 第二批标注的模型与绘制：水印（平铺/斜向/右下角）、印章贴纸、放大镜（光锥 + 带马赛克的放大底图）、测量线
Annotate/AnnotateExtrasMenus.cs: 工具栏与底栏弹出面板：印章贴纸面板、水印面板、图片调整面板、旋转翻转菜单与 Backdrop Studio 2.0 精调面板
Annotate/AnnotateTextStyleBar.cs: 上下文文字样式条（字体下拉含本机开源中文字体置顶、字号步进与滑块、粗体、背景胶囊色板、按键提示），按钮不抢焦点避免打断内联输入
Annotate/AnnotateToolOptionsBar.cs: 上下文工具选项条（箭头路径/经典与渐宽/自动对比描边/虚线、框线线型、4 款打码样式：像素格/高斯模糊/骨架屏/实心遮挡），与文字样式条互斥共享第二栏
Annotate/InPlaceTextService.cs: 原位改字执行者：ROI/全图 Windows OCR → Core Coons 背景补丁与样式估算 → 一次 Commit 加入 PatchAnnotation + TextAnnotation 并进入内联编辑
Annotate/MockupWindow.cs: Mockup：离屏 Viewport3D 把成图放到 3D 倾斜的圆角卡片上，渐变背景 + 投影；八个预设与 mac 同值
Annotate/AnnotateRenderer.cs: 把文档渲染为位图（导出与预览同一条路径，支持隐藏编辑中对象杜绝重影），渲染背景胶囊与自动反差描边文字、直/弯/锥形与反差描边箭头、4 款打码样式、序号指针箭头、PatchAnnotation 与美化 2.0 四背景源/五光影/八比例/Inset 顶栏/环境投影
Annotate/AnnotateCanvas.cs: 交互画布主文件：工具状态机、文字与原位改字交互、序号拖出指针箭头、Ctrl+D 复制、方向键微调、图像旋转/翻转与撤销重做
Annotate/AnnotateCanvas.Handles.cs: 交互画布手柄分部：框选八方向缩放手柄、直线/曲线箭头起终点与贝塞尔控制点手柄、文字四角等比缩放与右边换宽手柄、序号指针尖端手柄与悬停光标
Annotate/AnnotateWindow.cs: 标注窗口主文件：主工具栏、原位改字入口、颜色/线宽、背景、印章与水印面板、自动打码菜单、Snipaste/微信风格快捷复制（无选中对象 Ctrl+C 复制成图并即时反馈、空闲态 Enter/Ctrl+Enter 复制成图并关闭）、贴图/保存/另存为、Esc 逐层退出与未保存提示
Annotate/AnnotateWindow.TextEdit.cs: 标注窗口分部：上下文文字样式条接线、原位改字调度、无重影多行内联 TextBox 生命周期（Enter 换行 / Ctrl+Enter 提交 / Esc 取消）
Annotate/AutoRedactor.cs: 自动打码执行者：OCR 与人脸 → Core 算区域 → 一次 Commit 加模糊框，跳过已盖住的区域
Ocr/OcrService.cs: Windows.Media.Ocr 识别（按系统语言选引擎），RecognizeLinesAsync 输出原图像素的单词框；后台线程池位图缩放与 ZXing 二维码解码
Ocr/OcrResultCard.cs: OCR 可编辑双栏对照悬浮窗：可折叠左侧原图缩放预览、0ms 识别中骨架屏、钉住/防误丢失焦守卫、选区感知复制、合并断行（Ctrl+Shift+J）、还原原文、内置表格/代码/链接动作条、带原图一键原地接力翻译卡片（Ctrl+T）
Ocr/FaceService.cs: Windows.Media.FaceAnalysis 人脸检测，Gray8 输入，大图缩小后换算回原图
Settings/SettingsWindow.cs: 单例设置窗口，七个页面，修改即保存；支持直接滚动定位到截图页「文字识别（OCR）」与「截图翻译」区域
Settings/SettingsTranslateControls.cs: 截图页「截图翻译」渐进式披露卡片工厂：首屏互译语言行、默认服务单选、本机在线横幅、按需展开的常用推荐大模型快捷配置（免 Key 自动隐藏密钥框，账号预设换成登录行）与默认折叠的「高级翻译选项」抽屉；Loaded 探测本机服务，未配置接口时自动选中在线预设并填模型；Unloaded 与切换预设取消授权和探测
Settings/SettingsTranslateOAuth.cs: 浏览器授权控件：密钥框旁「一键网页授权 / 取消」与账号登录行「已登录：email · plan / 重新登录 / 取消」，持有唯一进行中授权的 CancellationTokenSource，成功结果交宿主落库、激活大模型服务并拉模型
Settings/SettingsTranslateLocalLive.cs: 本机服务在线感知：并发探测全部本机预设，给在线下拉项打绿色「● 名称 · 在线 (N)」标记，渲染「检测到本机 X 在线（N 个模型）· 免 API Key」横幅与「一键启用 / ✓ 已启用」按钮；择优规则在 Core
Settings/SettingsControls.cs: 设置行组件工厂（开关、选项、数字、文本、密钥、文件夹、快捷键录入、按钮）
Updates/UpdateService.cs: Velopack 从 GitHub Releases 后台检查并下载，通知点击后重启安装
Onboarding/WelcomeWindow.cs: 首次启动引导，只出现一次
Theme/Palette.cs: Rs.* 配色（浅/深）并跟随系统切换；Glyphs 图标码位
Infrastructure/Native.cs: 全部 P/Invoke 与小工具（窗口边界、隐身判断、进程路径、滚轮、鼠标穿透、显示器 DPI 查询、排除截屏 WDA_EXCLUDEFROMCAPTURE）
Infrastructure/ShellOpen.cs: 外部进程、资源管理器与系统模态对话框可见宿主窗口（DialogOwner）统一出口（路径加引号、.toml 记事本兜底、异常捕获记日志）
Infrastructure/Log.cs: 按天滚动的文本日志
Infrastructure/L10n.cs: 取文案、切换语言、XAML 的 {l:Loc key} 标记扩展
Infrastructure/Strings.cs: 中英文案表，一行一个 key
Diagnostics/SelfTest.Batch4.cs: 自检分部：超级钉图（像素网格、T 键翻译映射、边框美化、暂存架收纳展开）、静音提醒、丢弃录制、桌面图标、连续粘贴栈、斜杠搜索
Diagnostics/SelfTest.Composer.cs: 自检分部：拼接、Bento、长图切片（切线须落在空白行）、Mockup、图片调整与撤销
Diagnostics/SelfTest.cs: --selftest 真机自检：剪贴板入库、全屏截图、各窗口与纯白背景选区覆盖层对比度截图、超级钉图、OCR、表格还原、自动打码、第二批标注、二维码、滚动长截图、MP4 与 GIF 录屏与录制护栏、翻译卡片、rockshot:// 注册与分派、粘贴、快捷键，写 results.json
Assets/: Rockshot.ico、Rockshot-256.png、shutter.wav（CC0）

[PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md

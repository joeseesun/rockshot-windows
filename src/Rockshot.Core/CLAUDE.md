# Rockshot.Core/
> L2 | 父级: /CLAUDE.md

纯逻辑层，目标框架 net10.0，不依赖 WPF。App 层的所有规则判断都在这里，便于在 macOS 上单测。
与 macOS 版共享同一份契约：clipRecord 字段、分类顺序、搜索语法、命名变量、config.toml 键。

成员清单
Clips/ClipKind.cs: 剪贴条目类型枚举，ToStorage/FromStorage 用 camelCase 与 mac 库一致，SearchAliases 给 type: 搜索用
Clips/ClipRecord.cs: clipRecord 行模型与 ClipTags 规范化/编解码
Clips/ClipboardSnapshot.cs: 一次剪贴板读取的多种表示，32/64 MB 上限，ContentHash 按语义（文本、文件、图片像素）去重
Clips/ClipboardCapturePolicy.cs: 入库前准入与瘦身守卫（收录模式、内容三开关、伴生位图剥离、最小像素、单条上限、应用黑白名单与仅屏蔽图片）
Clips/ClipClassifier.cs: 分类顺序 文件→颜色→链接→代码→富文本→文本；IDE 进程名集合；颜色解析与标题生成
Clips/ClipFileFamily.cs: 扩展名 → 文件子分类（PDF、文档、表格、演示、网页、压缩包、视频、音频）
Clips/ClipFeed.cs: 面板条目抽象 FeedItem（剪贴/截图两种）、FeedCategory 与 FeedGroup、分类归属
Clips/ClipSearchQuery.cs: 搜索语法 #tag、type:、from:、is:fav 与普通词
Clips/ClipSmartQuery.cs: 智能搜索令牌层：斜杠令牌（/shot /code /today…）、app:、长边尺寸比较、斜杠建议与补全，照抄 mac ClipSmartQueryParser
Clips/PasteQueue.cs: 连续粘贴栈状态机（FIFO/LIFO、上膛、手按 Ctrl+V 消费、连续收集），照抄 mac PasteQueueManager
Clips/ClipAiExport.cs: 复制为 AI 优化图（长边 ≤ 1568）与 Markdown 的纯规则
Clips/ClipTextTransform.cs: 12 种文本转换（大小写、命名风格、JSON、Base64、URL）
Clips/FeedBuilder.cs: 合并剪贴与截图、按分类与查询过滤、按天分组
Clips/CfHtml.cs: HTML 片段包成 CF_HTML，偏移按 UTF-8 字节；表格粘到 Excel、WPS、飞书靠它
Storage/AppPaths.cs: 数据目录与配置路径，支持 ROCKSHOT_DATA_DIR / ROCKSHOT_CONFIG 覆盖；IsUncPath 判定网络路径并跳过 UI 线程初始目录磁盘探测
Storage/LibraryStore.cs: SQLite 资料库（clipRecord、captureHistory、captureFavorite、captureText、captureTag，v2 迁移），支持截图标签读写、条数/天数/磁盘配额修剪与仅清理图片，写后发 Changed
Storage/PayloadStore.cs: 剪贴载荷目录 <uuid>/manifest.json + N.bin / image.png + thumb.png（PNG 表示与原图共用同一文件消除双份落盘），统计占用与清理孤儿
Capture/AreaSelectionStateMachine.cs: 区域截图选区纯状态机（Hovering / PendingDrag / Dragging 隔离），防止松手瞬间 MouseMove(Released)、快拖、孤立 MouseUp 或捕获丢失把拖拽选区覆写成下方整窗
Capture/SelectionOverlayMath.cs: 选区覆盖层快捷键纯规则：HEX/RGB 颜色格式化（C/X 键）与 Space 拖动平移选区边界夹紧
Capture/CaptureShortcutTips.cs: 截屏选区左下角 1–2 条上下文快捷键提示轮换器（按 Area / Text / PickColor 模式轮换）
Capture/CaptureNaming.cs: 文件名模板渲染与重名追加 _2
Capture/ScrollStitcher.cs: 滚动长截图拼接与控制几何：行签名找位移、原像素复核、吸顶栏与底栏只留一份、高度上限、ScrollingCaptureOutcome 与安全内点目标坐标 ScrollingCaptureMath；PixelFrame 是 BGRA 帧的通用载体
Media/GifEncoder.cs: 流式 GIF 编码：只写变化的外接矩形、未变像素透明、静止帧并入上一帧；中位切分调色板与变长 LZW
Media/FrameScaler.cs: 面积平均缩小 BGRA 帧（GIF 长边 960）
Media/ImageAdjust.cs: 图片调整的像素算法：亮度、对比度、饱和度、色温、暗角与九个滤镜预设（mac 预设名的子集），恒等参数不改像素
Media/RecordingGuards.cs: 录屏防翻车：麦克风 dBFS 与电平表、开录 5 秒静音提醒状态机、重录/删除的两次点击确认，阈值照抄 mac
Media/RecordingMath.cs: 录屏码率公式（与 mac 同）、偶数尺寸、H.264 软硬编安全输出尺寸夹紧（≥64 偶数，软编等比 ≤2048）、GIF 尺寸与帧率上限、计时格式
Media/Mp4TimelinePolicy.cs: MP4 录屏时间线与回退纯策略：首帧归零、1 帧前瞻严格单调非重叠帧时长、音视频 EOF 裁决与 0x80004005 / MF_E_* / DXGI 硬件回退错误码判定
Input/DeepLink.cs: rockshot:// 与命令行动词的唯一路由表，路由与别名照抄 mac 版；不支持的功能解析为 null
Input/HotkeyGesture.cs: 快捷键文本 "Ctrl+Alt+Shift+4" 的解析与输出
Config/RockshotConfig.cs: config.toml 的强类型模型与默认快捷键；[capture.ocr] 含 after_action（copy|window）与 window_auto_copy；[capture.translate] 含 selected_engine、enabled_engines、primary_language、secondary_language、target_language；[recording] 段与 mac 同名键；Windows 独有键 [annotate] watermark_text、[recording] countdown_seconds 与 hide_desktop_icons、[clipboard] paste_queue_order
Config/ConfigStore.cs: 读写 TOML；保留未知键；任一值非法则整份回退默认并报告问题
Text/TextFold.cs: 搜索用的大小写与变音折叠（含纯 ASCII/CJK 单遍快路径）及 PngHeader 零解码读取 PNG 宽高
Text/OcrText.cs: OCR 结果拼行，删去中日韩字间空格
Ocr/OcrLayout.cs: OCR 输入模型 OcrBox、OcrWord、OcrLine；原图像素、原点左上；BoxOfRange 把字符区间换成单词框并集
Ocr/OcrRows.cs: 表格与代码共用的几何底座：按单词间距切单元格、按行聚类、中位数、终端列宽
Ocr/OcrTable.cs: 表格还原（列间空白竖带、合并格、去空列、段落与编号列表排除、数字列修复、表头判定）与 TSV、CSV、Markdown、HTML 输出
Ocr/OcrCode.cs: 代码还原（删行号单词、按左边缘量化缩进、按行距补空行、JSON 重排）与终端、JSON、YAML、源码分类
Ocr/OcrStructuredAnalyzer.cs: 唯一裁决点：表格、代码还是文字；代码优先，YAML 与无块结构的多列源码让给表格
Ocr/OcrResultSession.cs: OCR 可编辑结果窗纯领域状态机与双栏对照窗口布局规则 ComparisonWindowLayout：交付策略裁决（含 Alt 临时反转）、阶段状态、未保存修改防误丢失焦守卫、选区优先文本、合并断行、还原原文与链接识别
Translate/TranslationProviderCatalog.cs: SubCast / Capwise 常用推荐置顶、账号登录（Codex / ChatGPT）、中转平台、本机免 Key（Magpie / Ollama / LM Studio / MLX / vLLM）、更多厂商与自定义接口预设表，含渐进式披露展开规则、协议区分（OpenAI / Anthropic Messages）、OpenCode / Magpie 请求头与 14 项环境变量 Key 回退；预设携带 TranslationOAuthFlow；本机在线择优 Magpie → Ollama → LM Studio → MLX → vLLM；oauth: 凭据永不当普通 Key 发送
Translate/TranslationOAuthProtocol.cs: 浏览器授权与账号登录纯协议（对齐 SubCast oauth.rs）：RFC 7636 PKCE、TokenDance / OpenRouter / Codex / ChatGPT 授权 URL 与回调解析、JWT 声明提取与 iss/aud/nonce/scope 校验、oauth:<base64> 凭据编解码、刷新请求、Responses 请求与 SSE 解析、账号模型目录过滤
Translate/TranslationText.cs: Bob 式翻译纯规则：目标语言表、第一/第二语言对解析、双向自动选目标（30% 汉字混合中英阈值 + 15% 假名/谚文守卫）、同语种目标引导判定、PDF 合并换行 MergeLineBreaks、多服务列表解析、Google 语言码与 TTS 分片地址、gtx / OpenAI Chat / Anthropic Messages（含 system+user 分离）请求与解析、包装标签剥离 StripWrapperTags 与提示词泄露检测 IsPromptLeak、模型发现 URL 与 JSON 解析、句界无损分块
Translate/TranslationResultCache.cs: 64 条线程安全 LRU 内存翻译缓存，按 (TextHash, EngineKey, SourceCode, TargetCode) 索引
Annotate/AnnotateMath.cs: 标注第二批工具的纯规则：贴纸表（与 mac 同色同字）、水印平铺网格、放大镜倍率与外公切线、测量吸附与文案
Annotate/TextAnnotationMath.cs: 文字标注与反差描边纯规则：多行按键裁决（Enter 换行 / Ctrl+Enter 提交 / Esc 取消）、字号夹取与等比缩放、标签内边距与圆角、精选字体表（含可选开源中文字体）、浅深色反差描边色与箭头描边宽
Annotate/InPlaceTextPatch.cs: 原位改字纯算法（BGRA32）：OCR 单击整行与框选多行匹配（合并中日韩字间空格）、外侧 2px 三邻域中位数采样 + Coons 双线性背景补丁合成、前景色/字号/粗体估算
Annotate/AnnotateCoreRules.cs: 标注核心几何、像素算子与快捷键守卫：AnnotateShortcutRules（Ctrl+C 与 Enter/Ctrl+Enter 纯守卫）、直/弯箭头与锥形箭头多边形（ArrowGeometryMath）、实线/虚线/点线规则（LineDashRules）、高斯模糊与骨架屏采样（RedactionPixelOps）、90° 旋转与翻转坐标/像素变换（ImageTransformMath）
Annotate/BackdropStudioModels.cs: 截图美化 2.0 共享模型与纯计算（8 套纹理预设、5 套光影枚举、8 种画布比例布局、同心内圆角、壁纸填充计算、纯色外缘采样与环境染色阴影）
Composer/ComposerLayout.cs: 拼图工作室纯几何：多图条带（Smart 按 1.35 宽高比选方向）与六种前后对比/Bento 版式，照抄 mac 常量
Composer/SmartSlicer.cs: 长图切片：逐行能量、目标页高、在空白谷里下刀，照抄 mac SmartImageSlicerService
Composer/MockupPreset.cs: 八个 3D 倾斜预设（角度、透视、留白）与相机视角换算
Pin/PinRules.cs: 超级钉图纯规则：透明度、穿透账本与解锁热区、像素网格阈值、滚轮缩放、等比缩放与工作区夹紧、贴边折叠与右侧暂存架锚点夹紧、过期临时文件清理、单键命令（T 翻译文字、O 识别文字、B 边框美化、E 收纳）、HUD，照抄 mac QuickAccessSuperPinModels
Privacy/SensitiveDataDetector.cs: 敏感文字规则：邮箱、银行卡（Luhn）、手机号、身份证（校验位）、SSN、IPv4、凭据、令牌、链接
Privacy/SensitiveRegions.cs: 字符区间 → 像素框，加边距、裁剪、合并；人脸框外扩规则

[PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md

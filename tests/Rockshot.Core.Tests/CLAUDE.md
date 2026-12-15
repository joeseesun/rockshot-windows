# Rockshot.Core.Tests/
> L2 | 父级: /CLAUDE.md

xunit 单测，只引用 Rockshot.Core，macOS 与 Windows 都能跑。

成员清单
AnnotateMathTests.cs: 贴纸表与 mac 对齐、平铺水印铺满旋转后的四角、切线相切、放大镜倍率、测量吸附与文案、水印文字配置读写
AnnotateWave2Tests.cs: 曲线/锥形箭头几何与命中测试、虚线规则、高斯模糊与骨架边界采样、90° 旋转与翻转像素/坐标往返、选区色值格式与边界夹紧平移
TextAnnotationTests.cs: 多行文字按键裁决、字号夹取与等比缩放、标签边距圆角与字体表、反差描边色与箭头描边宽、Coons 纯色/渐变背景补丁精度、前景色与粗细估算、OCR 单击/多行框选匹配
ClipClassifierTests.cs: 分类顺序、链接与代码判定、颜色解析、标题生成
ComposerTests.cs: 条带等高等宽、Smart 选方向、六种版式不越界不重叠、长图切线只落在空白行、目标页高公式、图片调整方向、Mockup 预设
DeepLinkTests.cs: 与 mac 版对齐的规范路由、别名、设置页映射、?file= 参数、命令行动词
FeedAndSearchTests.cs: 搜索语法、分类过滤、按天分组、文本转换
ScrollStitcherTests.cs: 合成带吸顶栏与底栏的长页面，按不等步长滚动，拼回长图逐像素一致；平坦帧拒绝；高度上限
RecordingTests.cs: GIF 往返（内置最小解码器）、静止帧合并、量化误差、码率与尺寸规则（含 H.264 软编 2048 上限与 64 下限夹紧）、MP4 时间线归零/非重叠时长/音视频 EOF/硬件回退错误码裁决、[recording] 配置读写
TranslationTests.cs: 第一/第二语言对解析、30% 汉字混合中英阈值与假名/谚文守卫、同语种目标引导判定、SubCast 常用推荐 6 项置顶分组与渐进式披露规则、Anthropic /v1/messages 请求与解析、OpenCode / Magpie 请求头与环境变量 Key 回退、模型发现 URL 与 OpenAI/Gemini/Ollama JSON 解析、TTS 分片与无损句界分块、64 条线程安全 LRU 缓存
TranslationOAuthTests.cs: RFC 7636 PKCE 向量、oauth:<base64> 往返、四种授权 URL 与回调交换、JWT 声明提取与 ChatGPT iss/aud/nonce/scope 校验、刷新沿用旧凭据、Responses SSE 增量与失败、账号模型可见性过滤、预设 OAuth 元数据、本机在线择优
StorageAndConfigTests.cs: SQLite 去重与修剪、载荷读写、命名模板、UNC 路径识别与无阻塞初始目录解析、TOML 读写（含 [capture.ocr] 与 [capture.translate] 往返与未知键保留）与非法值回退、快捷键解析
OcrStructureAndPrivacyTests.cs: 合成单词框模拟 Windows OCR，覆盖表格、代码、结构判定、敏感信息、打码区域与 CF_HTML 偏移
OcrResultSessionTests.cs: OCR 交付策略（含 Alt 临时反转）、阶段状态机、未保存编辑防误丢守卫、选区优先文本、合并断行、还原原文与链接识别
PasteQueueAndSmartSearchTests.cs: 斜杠令牌与补全、app: 与尺寸令牌、连续粘贴栈上膛与消费、FIFO/LIFO、连续收集、AI 优化图尺寸与 Markdown（Windows 路径）、paste_queue_order 读写
PinAndRecordingGuardTests.cs: 超级钉图透明度、穿透账本、像素网格、滚轮缩放、贴边折叠几何、单键命令（T 翻译文字）；麦克风电平、静音提醒、重录/删除确认
TextAndLocalizationTests.cs: OCR 拼行；静态扫描 App 源码，断言每个界面文案 key（含 translate.*、ocr.*）都在 Strings 表里、中英双语非空且无重复 key、带 {0} 的文案都经过 string.Format
ClipboardCapturePolicyTests.cs: 收录模式、内容开关、伴生图剥离、最小像素、单条上限、应用仅屏蔽图片、PNG 单份落盘、总配额淘汰、清理图片与 TOML 往返

[PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md

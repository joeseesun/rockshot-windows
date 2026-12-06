# Rockshot.Core.Tests/
> L2 | 父级: /CLAUDE.md

xunit 单测，只引用 Rockshot.Core，macOS 与 Windows 都能跑。

成员清单
ClipClassifierTests.cs: 分类顺序、链接与代码判定、颜色解析、标题生成
FeedAndSearchTests.cs: 搜索语法、分类过滤、按天分组、文本转换
StorageAndConfigTests.cs: SQLite 去重与修剪、载荷读写、命名模板、TOML 读写与非法值回退、快捷键解析
OcrStructureAndPrivacyTests.cs: 合成单词框模拟 Windows OCR，覆盖表格、代码、结构判定、敏感信息、打码区域与 CF_HTML 偏移
TextAndLocalizationTests.cs: OCR 拼行；静态扫描 App 源码，断言每个界面文案 key 都在 Strings 表里，带 {0} 的文案都经过 string.Format
ClipboardCapturePolicyTests.cs: 收录模式、内容开关、伴生图剥离、最小像素、单条上限、应用仅屏蔽图片、PNG 单份落盘、总配额淘汰、清理图片与 TOML 往返

[PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md

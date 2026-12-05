# Rockshot.Core/
> L2 | 父级: /CLAUDE.md

纯逻辑层，目标框架 net10.0，不依赖 WPF。App 层的所有规则判断都在这里，便于在 macOS 上单测。
与 macOS 版共享同一份契约：clipRecord 字段、分类顺序、搜索语法、命名变量、config.toml 键。

成员清单
Clips/ClipKind.cs: 剪贴条目类型枚举，ToStorage/FromStorage 用 camelCase 与 mac 库一致，SearchAliases 给 type: 搜索用
Clips/ClipRecord.cs: clipRecord 行模型与 ClipTags 规范化/编解码
Clips/ClipboardSnapshot.cs: 一次剪贴板读取的多种表示，32/64 MB 上限，ContentHash 按语义（文本、文件、图片像素）去重
Clips/ClipClassifier.cs: 分类顺序 文件→颜色→链接→代码→富文本→文本；IDE 进程名集合；颜色解析与标题生成
Clips/ClipFileFamily.cs: 扩展名 → 文件子分类（PDF、文档、表格、演示、网页、压缩包、视频、音频）
Clips/ClipFeed.cs: 面板条目抽象 FeedItem（剪贴/截图两种）、FeedCategory 与 FeedGroup、分类归属
Clips/ClipSearchQuery.cs: 搜索语法 #tag、type:、from:、is:fav 与普通词
Clips/ClipTextTransform.cs: 12 种文本转换（大小写、命名风格、JSON、Base64、URL）
Clips/FeedBuilder.cs: 合并剪贴与截图、按分类与查询过滤、按天分组
Storage/AppPaths.cs: 数据目录与配置路径，支持 ROCKSHOT_DATA_DIR / ROCKSHOT_CONFIG 覆盖
Storage/LibraryStore.cs: SQLite 资料库（clipRecord、captureHistory、captureFavorite、captureText），写后发 Changed
Storage/PayloadStore.cs: 剪贴载荷目录 <uuid>/manifest.json + N.bin + image.png + thumb.png，清理孤儿
Capture/CaptureNaming.cs: 文件名模板渲染与重名追加 _2
Input/HotkeyGesture.cs: 快捷键文本 "Ctrl+Alt+Shift+4" 的解析与输出
Config/RockshotConfig.cs: config.toml 的强类型模型与默认快捷键
Config/ConfigStore.cs: 读写 TOML；保留未知键；任一值非法则整份回退默认并报告问题
Text/TextFold.cs: 搜索用的大小写与全半角折叠
Text/OcrText.cs: OCR 结果拼行，删去中日韩字间空格

[PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md

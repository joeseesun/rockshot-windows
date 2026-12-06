# Rockshot for Windows - 截图与剪贴板合一的 Windows 托盘工具
.NET 10 (SDK 10.0.404) + WPF (Fluent 主题) + WinForms NotifyIcon + Microsoft.Data.Sqlite 11.0.0 + Tomlyn 2.11.1 + Velopack 1.2.161 + SkiaSharp 4.159.0 + ZXing.Net 0.16.11 + NAudio.Wasapi 2.2.1 + xunit 2.9.3

macOS 版在 joeseesun/rockshot。跨平台契约（数据结构、分类规则、配置键、快捷键映射）写在该仓库
docs/spec/CROSS_PLATFORM.md；功能对齐表在 docs/spec/WINDOWS_PARITY.md。改契约先改那里，再改这里。

<directory>
src/Rockshot.Core/ - 纯 .NET 逻辑层，无 UI，跨平台可测 (13 子目录: Clips, Storage, Config, Capture, Input, Text, Ocr, Privacy, Media, Translate, Annotate, Composer, Pin)
src/Rockshot.App/ - WPF 应用层：截图、剪贴板监听与面板、标注、贴图、设置、更新、自检 (16 子目录: Shell, Capture, Recording, Translate, Clipboard, Annotate, Composer, Pin, QuickAccess, Settings, Ocr, Updates, Onboarding, Theme, Infrastructure, Diagnostics)
tests/Rockshot.Core.Tests/ - Core 单测与界面文案覆盖扫描 (14 个测试文件)
assets/brand/ - 1024 图标原图
.github/workflows/ - ci.yml 真机自检与命令行退出码；release.yml 打 v* 标签后用 Velopack 发布；install-check.yml 静默安装、运行、卸载验收
</directory>

<config>
Rockshot.slnx - 解决方案：Core、App、Core.Tests
Directory.Build.props - 统一版本号 0.4.0、LangVersion、Nullable
src/Rockshot.App/app.manifest - PerMonitorV2 DPI、长路径
THIRD_PARTY_NOTICES.md - 快门音效与 NuGet 依赖许可
</config>

开发约定：
- Mac 上可编译（EnableWindowsTargeting），不能运行。运行验收只看 CI 的 selftest artifact（每个窗口一张 PNG + results.json）。
- 依赖方向：App → Core。Core 不引用 WPF，所有规则放 Core 并写单测。
- 用户数据：%LOCALAPPDATA%\Rockshot（library.sqlite、ClipboardLibrary、Captures、Logs）；配置：~/.config/rockshot/config.toml。
  环境变量 ROCKSHOT_DATA_DIR / ROCKSHOT_CONFIG 覆盖两者，自检用它隔离数据。
- Velopack packId 固定 ai.qiaomu.rockshot，安装目录不能与数据目录重名。
- 界面文案只写在 src/Rockshot.App/Infrastructure/Strings.cs；测试会扫出缺失的 key。

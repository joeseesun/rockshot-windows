/**
 * [INPUT]: 依赖 Capture/CaptureNaming 的默认模板
 * [OUTPUT]: RockshotConfig 及其分段（General、Capture、AfterCapture、Ocr、Translate、Annotate、QuickAccess、History、Clipboard、Shortcuts）、AreaSelectionStyle、ImageFormat、OcrAfterAction、QuickAccessPosition、ClipboardCaptureMode、ClipboardAppFilterMode、ShortcutAction
 * [POS]: 全部用户设置的内存模型，带默认值。ConfigStore 负责与 config.toml 互转；
 *        App 层只读写这个对象，再调用 ConfigStore.Save。键名与默认值见 CROSS_PLATFORM.md 第 5 节。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;
using Rockshot.Core.Clips;

namespace Rockshot.Core.Config;

public enum ImageFormat { Png, Jpeg, Webp }
public enum AreaSelectionStyle { Instant, Floating }
public enum RecordingOutput { Video, Gif }
public enum RecordingQuality { High, Medium, Low }

public enum QuickAccessPosition { TopLeading, TopTrailing, BottomLeading, BottomTrailing }

public enum ClipboardCaptureMode { All, Light, CollectOnly }

public enum ClipboardAppFilterMode { Exclude, Include }

public enum OcrAfterAction { Copy, Window }

/// <summary>可绑定全局快捷键的动作。存储名见 ShortcutActions.Key。</summary>
public enum ShortcutAction { Area, Fullscreen, RepeatArea, ActiveWindow, Ocr, Clipboard, Annotate, ComposeBento, DelayedCapture, PickColor, ScrollingCapture, Record, Translate }

public static class ShortcutActions
{
    public static string Key(this ShortcutAction a) => a switch
    {
        ShortcutAction.Area => "area",
        ShortcutAction.Fullscreen => "fullscreen",
        ShortcutAction.RepeatArea => "repeat_area",
        ShortcutAction.ActiveWindow => "active_window",
        ShortcutAction.Ocr => "ocr",
        ShortcutAction.Clipboard => "clipboard",
        ShortcutAction.Annotate => "annotate",
        ShortcutAction.ComposeBento => "compose_bento",
        ShortcutAction.DelayedCapture => "delayed_capture",
        ShortcutAction.PickColor => "pick_color",
        ShortcutAction.ScrollingCapture => "scrolling_capture",
        ShortcutAction.Record => "record",
        ShortcutAction.Translate => "translate",
        _ => a.ToString(),
    };

    /// <summary>默认快捷键。空字符串表示未绑定。</summary>
    public static string Default(this ShortcutAction a) => a switch
    {
        ShortcutAction.Area => "Ctrl+Shift+4",
        ShortcutAction.Fullscreen => "Ctrl+Shift+3",
        ShortcutAction.RepeatArea => "Ctrl+Alt+Shift+4",
        ShortcutAction.ActiveWindow => "Ctrl+Shift+9",
        ShortcutAction.Ocr => "Ctrl+Shift+2",
        ShortcutAction.Clipboard => "Ctrl+Shift+V",
        ShortcutAction.Annotate => "Ctrl+Shift+A",
        ShortcutAction.ComposeBento => "Ctrl+Alt+Shift+B",
        ShortcutAction.ScrollingCapture => "Ctrl+Shift+6",
        ShortcutAction.Record => "Ctrl+Shift+5",
        ShortcutAction.Translate => "Ctrl+Shift+1",
        _ => "",
    };
}

public sealed class RockshotConfig
{
    public GeneralSection General { get; set; } = new();
    public CaptureSection Capture { get; set; } = new();
    public AfterCaptureSection AfterCapture { get; set; } = new();
    public RecordingSection Recording { get; set; } = new();
    public OcrSection Ocr { get; set; } = new();
    public TranslateSection Translate { get; set; } = new();
    public AnnotateSection Annotate { get; set; } = new();
    public QuickAccessSection QuickAccess { get; set; } = new();
    public HistorySection History { get; set; } = new();
    public ClipboardSection Clipboard { get; set; } = new();
    public Dictionary<ShortcutAction, string> Shortcuts { get; set; } =
        Enum.GetValues<ShortcutAction>().ToDictionary(a => a, a => a.Default());

    public sealed class GeneralSection
    {
        /// <summary>"system" | "en" | "zh-Hans"</summary>
        public string Language { get; set; } = "system";
        public bool PlaySounds { get; set; } = true;
        public bool StartAtLogin { get; set; }
        public string ExportLocation { get; set; } = "~/Pictures/Rockshot";
    }

    public sealed class CaptureSection
    {
        public string ScreenshotTemplate { get; set; } = CaptureNaming.DefaultScreenshotTemplate;
        public ImageFormat Format { get; set; } = ImageFormat.Png;
        public AreaSelectionStyle AreaSelectionStyle { get; set; } = AreaSelectionStyle.Instant;
        public bool ShowCursor { get; set; }
        public bool IncludeRockshotInScreenshots { get; set; }
        public int DelayedCaptureSeconds { get; set; } = 3;
        public bool ShowMagnifier { get; set; } = true;
        public bool ShowShortcutTips { get; set; } = true;
        public bool ComparisonWindowShowsImagePane { get; set; } = true;
    }

    /// <summary>[recording] 段，键与 macOS 同名。format 只认 mp4（mac 的 mov 读到时按 mp4 处理）。</summary>
    public sealed class RecordingSection
    {
        public string Template { get; set; } = CaptureNaming.DefaultRecordingTemplate;
        public RecordingOutput Output { get; set; } = RecordingOutput.Video;
        public RecordingQuality Quality { get; set; } = RecordingQuality.High;
        public int Fps { get; set; } = 30;
        public bool SystemAudio { get; set; } = true;
        public bool Microphone { get; set; } = true;
        public bool ShowCursor { get; set; } = true;
        /// <summary>Windows 独有键 countdown_seconds：开录前倒数秒数，0 或 3（mac 存在偏好里，默认 3）。</summary>
        public int CountdownSeconds { get; set; } = 3;
        /// <summary>Windows 独有键 hide_desktop_icons：录制时隐藏桌面图标，结束后恢复。</summary>
        public bool HideDesktopIcons { get; set; }
    }

    public sealed class OcrSection
    {
        public OcrAfterAction AfterAction { get; set; } = OcrAfterAction.Copy;
        public bool WindowAutoCopy { get; set; }
    }

    public sealed class TranslateSection
    {
        public string SelectedEngine { get; set; } = "free:google";
        public List<string> EnabledEngines { get; set; } = ["free:google"];
        public string PrimaryLanguage { get; set; } = "system";
        public string SecondaryLanguage { get; set; } = "en";
        public string TargetLanguage { get; set; } = "";
        public string EndpointBaseUrl { get; set; } = "";
        public string EndpointModel { get; set; } = "";
    }

    /// <summary>[annotate] 段：标注工具默认值、水印、记忆的非白色背景纯色/内边色与默认侧栏展开状态。</summary>
    public sealed class AnnotateSection
    {
        public string WatermarkText { get; set; } = "";
        public string LastSolidColor { get; set; } = "#1E293B";
        public string LastInsetColor { get; set; } = "#0F172A";
        public bool ShowSidebarOnOpen { get; set; } = true;
        public bool ScrollWheelAdjustEnabled { get; set; } = true;
        public double StrokeWidth { get; set; } = 4.0;
        public string Color { get; set; } = "#EF4444";
        public string DashStyle { get; set; } = "solid";
        public double CornerRadius { get; set; } = 3.0;
        public int BlurIntensity { get; set; } = 10;
        public double FontSize { get; set; } = 22.0;
        public bool FontBold { get; set; } = true;
        public string BlurStyle { get; set; } = "pixelated";
        public string ArrowPathStyle { get; set; } = "straight";
        public string ArrowBodyStyle { get; set; } = "tapered";
        public bool ArrowOutline { get; set; } = true;
    }

    public sealed class AfterCaptureSection
    {
        public bool Save { get; set; } = true;
        public bool QuickAccess { get; set; } = true;
        public bool CopyFile { get; set; } = true;
        public bool OpenAnnotate { get; set; }
    }

    public sealed class QuickAccessSection
    {
        public bool Enabled { get; set; } = true;
        public QuickAccessPosition Position { get; set; } = QuickAccessPosition.BottomTrailing;
        public bool AutoDismiss { get; set; } = true;
        public double AutoDismissDelay { get; set; } = 8.0;
        public bool PauseCountdownOnHover { get; set; } = true;
        /// <summary>钉图边框美化开关（默认关闭，记住上次选择）。</summary>
        public bool PinBeautifyEnabled { get; set; }
        /// <summary>钉图边框美化渐变预设索引（与标注/拼图共享预设表）。</summary>
        public int PinBeautifyGradientIndex { get; set; } = 1;
    }

    public sealed class HistorySection
    {
        public bool Enabled { get; set; } = true;
        public int RetentionDays { get; set; } = 30;
        public int MaxCount { get; set; } = 500;
    }

    public sealed class ClipboardSection
    {
        public bool Enabled { get; set; } = true;
        public ClipboardCaptureMode CaptureMode { get; set; } = ClipboardCaptureMode.All;
        public bool CaptureText { get; set; } = true;
        public bool CaptureImages { get; set; } = true;
        public bool CaptureFiles { get; set; } = true;
        public int MaxItemMb { get; set; } = 15;
        public int MaxStorageMb { get; set; } = 500;
        public bool IgnoreSmallImages { get; set; }
        public bool StripCompanionImages { get; set; } = true;
        public ClipboardAppFilterMode AppFilterMode { get; set; } = ClipboardAppFilterMode.Exclude;
        public int MaxCount { get; set; } = 1000;
        public int RetentionDays { get; set; } = 30;
        public bool PasteOnSelect { get; set; } = true;
        public bool RecognizeImageText { get; set; } = true;
        public bool IncludeCaptures { get; set; } = true;
        public List<string> ExcludedApps { get; set; } =
            ["1password.exe", "keepass.exe", "keepassxc.exe", "bitwarden.exe", "dashlane.exe", "enpass.exe", "lastpass.exe"];
        public List<string> AllowedApps { get; set; } = [];
        public List<string> ImageExcludedApps { get; set; } = [];
        /// <summary>Windows 独有键 paste_queue_order：连续粘贴栈的顺序 fifo | lifo（mac 存在偏好 pasteQueueOrder）。</summary>
        public PasteQueueOrder PasteQueueOrder { get; set; } = PasteQueueOrder.Fifo;
    }
}

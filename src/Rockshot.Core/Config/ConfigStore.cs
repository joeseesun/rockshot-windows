/**
 * [INPUT]: 依赖 Tomlyn 的 TomlSerializer / TomlTable；依赖 Config/RockshotConfig、Input/HotkeyGesture
 * [OUTPUT]: ConfigStore（Load / Save / Import / Parse）、ConfigIssue
 * [POS]: config.toml 与 RockshotConfig 的唯一转换层。规则与 macOS 版一致:
 *        未知键原样保留、不报错；任一已知键类型或取值错误，整份不导入。
 *        保存时只改写已知键，用户手写的其他段（如 macOS 专有键）不丢。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;
using Rockshot.Core.Input;
using Tomlyn;
using Tomlyn.Model;

namespace Rockshot.Core.Config;

public sealed record ConfigIssue(string Key, string Message);

public sealed class ConfigStore
{
    private readonly string path;
    /// <summary>上次读到的完整表；保存时在它上面改写已知键，保留未知键。</summary>
    private TomlTable document = new();

    public ConfigStore(string path) => this.path = path;

    public string FilePath => path;

    // ============================================================
    // MARK: - Load / Save
    // ============================================================

    /// <summary>读配置。文件不存在或有错误时返回默认值，错误放进 issues。</summary>
    public RockshotConfig Load(out IReadOnlyList<ConfigIssue> issues)
    {
        if (!File.Exists(path))
        {
            issues = [];
            document = new TomlTable();
            return new RockshotConfig();
        }
        var (config, table, found) = Parse(File.ReadAllText(path));
        issues = found;
        if (found.Count > 0) return new RockshotConfig();
        document = table!;
        if (ApplyLegacyShortcutMigrations(document, config!))
            Save(config!);
        return config!;
    }

    public void Save(RockshotConfig config)
    {
        Write(document, config);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, TomlSerializer.Serialize(document));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>导入外部文件。有错误时什么都不改，返回错误。</summary>
    public IReadOnlyList<ConfigIssue> Import(string sourceFile, out RockshotConfig? imported)
    {
        var (config, table, issues) = Parse(File.ReadAllText(sourceFile));
        imported = null;
        if (issues.Count > 0) return issues;
        document = table!;
        imported = config;
        Save(config!);
        return [];
    }

    public void Export(RockshotConfig config, string destination)
    {
        Write(document, config);
        File.WriteAllText(destination, TomlSerializer.Serialize(document));
    }

    // ============================================================
    // MARK: - Parse
    // ============================================================

    public static (RockshotConfig? Config, TomlTable? Table, IReadOnlyList<ConfigIssue> Issues) Parse(string text)
    {
        TomlTable table;
        try
        {
            table = TomlSerializer.Deserialize<TomlTable>(text) ?? new TomlTable();
        }
        catch (Exception e)
        {
            return (null, null, [new ConfigIssue("", e.Message)]);
        }

        var issues = new List<ConfigIssue>();
        var c = new RockshotConfig();
        var r = new Reader(table, issues);

        r.String("general", "language", v => c.General.Language = v, "system", "en", "zh-Hans");
        r.Bool("general", "play_sounds", v => c.General.PlaySounds = v);
        r.Bool("general", "start_at_login", v => c.General.StartAtLogin = v);
        r.String("general", "export_location", v => c.General.ExportLocation = v);

        r.String("capture.naming", "screenshot_template", v => c.Capture.ScreenshotTemplate = v);
        r.String("capture.screenshot", "format", v => c.Capture.Format = v switch
        {
            "jpeg" or "jpg" => ImageFormat.Jpeg,
            "webp" => ImageFormat.Webp,
            _ => ImageFormat.Png,
        }, "png", "jpeg", "jpg", "webp", "heic", "avif");
        r.String("capture.screenshot", "area_selection_style", v => c.Capture.AreaSelectionStyle = v == "floating" ? AreaSelectionStyle.Floating : AreaSelectionStyle.Instant, "instant", "floating");
        r.Bool("capture.screenshot", "show_cursor", v => c.Capture.ShowCursor = v);
        r.Bool("capture.screenshot", "include_rockshot", v => c.Capture.IncludeRockshotInScreenshots = v);
        r.Int("capture.screenshot", "delayed_capture_seconds", v => c.Capture.DelayedCaptureSeconds = v, 1, 60);
        r.Bool("capture.screenshot", "show_magnifier_by_default", v => c.Capture.ShowMagnifier = v);
        r.Bool("capture.screenshot", "show_shortcut_tips", v => c.Capture.ShowShortcutTips = v);
        r.Bool("capture.screenshot", "comparison_window_shows_image_pane", v => c.Capture.ComparisonWindowShowsImagePane = v);

        r.String("capture.naming", "recording_template", v => c.Recording.Template = v);
        r.String("recording", "output_mode", v => c.Recording.Output = v == "gif" ? RecordingOutput.Gif : RecordingOutput.Video, "video", "gif");
        r.String("recording", "quality", v => c.Recording.Quality = Enum.Parse<RecordingQuality>(v, ignoreCase: true), "high", "medium", "low");
        r.Int("recording", "fps", v => c.Recording.Fps = v, 10, 60);
        r.Bool("recording", "capture_system_audio", v => c.Recording.SystemAudio = v);
        r.Bool("recording", "capture_microphone", v => c.Recording.Microphone = v);
        r.Bool("recording", "show_cursor", v => c.Recording.ShowCursor = v);
        r.Int("recording", "countdown_seconds", v => c.Recording.CountdownSeconds = v, 0, 10);
        r.Bool("recording", "hide_desktop_icons", v => c.Recording.HideDesktopIcons = v);

        r.String("capture.ocr", "after_action", v => c.Ocr.AfterAction = v == "window" ? OcrAfterAction.Window : OcrAfterAction.Copy, "copy", "window");
        r.Bool("capture.ocr", "window_auto_copy", v => c.Ocr.WindowAutoCopy = v);

        var hasEnabledEngines = false;
        r.String("capture.translate", "target_language", v => c.Translate.TargetLanguage = v);
        r.String("capture.translate", "primary_language", v => c.Translate.PrimaryLanguage = v);
        r.String("capture.translate", "secondary_language", v => c.Translate.SecondaryLanguage = v);
        r.String("capture.translate", "selected_engine", v => c.Translate.SelectedEngine = v);
        r.StringList("capture.translate", "enabled_engines", v =>
        {
            hasEnabledEngines = true;
            c.Translate.EnabledEngines = v.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        });
        if (!hasEnabledEngines || c.Translate.EnabledEngines.Count == 0)
        {
            var fallback = string.IsNullOrWhiteSpace(c.Translate.SelectedEngine) ? "free:google" : c.Translate.SelectedEngine.Trim();
            c.Translate.EnabledEngines = [fallback];
        }
        r.String("capture.translate", "endpoint_base_url", v => c.Translate.EndpointBaseUrl = v);
        r.String("capture.translate", "endpoint_model", v => c.Translate.EndpointModel = v);
        r.String("annotate", "watermark_text", v => c.Annotate.WatermarkText = v);
        r.String("annotate", "last_solid_color", v => c.Annotate.LastSolidColor = v);
        r.String("annotate", "last_inset_color", v => c.Annotate.LastInsetColor = v);
        r.Bool("annotate", "show_sidebar_on_open", v => c.Annotate.ShowSidebarOnOpen = v);
        r.Bool("annotate", "scroll_wheel_adjust_enabled", v => c.Annotate.ScrollWheelAdjustEnabled = v);
        r.Double("annotate", "stroke_width", v => c.Annotate.StrokeWidth = v, 1, 20);
        r.String("annotate", "color", v => c.Annotate.Color = v);
        r.String("annotate", "dash_style", v => c.Annotate.DashStyle = v, "solid", "dashed", "dotted");
        r.Double("annotate", "corner_radius", v => c.Annotate.CornerRadius = v, 0, 80);
        r.Int("annotate", "blur_intensity", v => c.Annotate.BlurIntensity = v, 1, 40);
        r.Double("annotate", "font_size", v => c.Annotate.FontSize = v, 8, 144);
        r.Bool("annotate", "font_bold", v => c.Annotate.FontBold = v);
        r.String("annotate", "blur_style", v => c.Annotate.BlurStyle = v, "pixelated", "gaussian", "skeleton", "solid", "mosaic", "blur");
        r.String("annotate", "arrow_path_style", v => c.Annotate.ArrowPathStyle = v, "straight", "curvedLeft", "curvedRight", "left", "right");
        r.String("annotate", "arrow_body_style", v => c.Annotate.ArrowBodyStyle = v, "classic", "tapered");
        r.Bool("annotate", "arrow_outline", v => c.Annotate.ArrowOutline = v);

        r.Bool("capture.after.screenshot", "save", v => c.AfterCapture.Save = v);
        r.Bool("capture.after.screenshot", "quick_access", v => c.AfterCapture.QuickAccess = v);
        r.Bool("capture.after.screenshot", "copy_file", v => c.AfterCapture.CopyFile = v);
        r.Bool("capture.after.screenshot", "open_annotate", v => c.AfterCapture.OpenAnnotate = v);

        r.Bool("quick_access", "enabled", v => c.QuickAccess.Enabled = v);
        r.String("quick_access", "position", v => c.QuickAccess.Position = Enum.Parse<QuickAccessPosition>(v, ignoreCase: true),
            "topLeading", "topTrailing", "bottomLeading", "bottomTrailing");
        r.Bool("quick_access", "auto_dismiss", v => c.QuickAccess.AutoDismiss = v);
        r.Double("quick_access", "auto_dismiss_delay", v => c.QuickAccess.AutoDismissDelay = v, 1, 120);
        r.Bool("quick_access", "pause_countdown_on_hover", v => c.QuickAccess.PauseCountdownOnHover = v);
        r.Bool("quick_access", "pin_beautify_enabled", v => c.QuickAccess.PinBeautifyEnabled = v);
        r.Int("quick_access", "pin_beautify_gradient", v => c.QuickAccess.PinBeautifyGradientIndex = v, 0, 32);

        r.Bool("history", "enabled", v => c.History.Enabled = v);
        r.Int("history", "retention_days", v => c.History.RetentionDays = v, 0, 3650);
        r.Int("history", "max_count", v => c.History.MaxCount = v, 0, 100000);

        r.Bool("clipboard", "enabled", v => c.Clipboard.Enabled = v);
        r.String("clipboard", "capture_mode", v => c.Clipboard.CaptureMode = v switch
        {
            "light" => ClipboardCaptureMode.Light,
            "collectOnly" => ClipboardCaptureMode.CollectOnly,
            _ => ClipboardCaptureMode.All,
        }, "all", "light", "collectOnly");
        r.Bool("clipboard", "capture_text", v => c.Clipboard.CaptureText = v);
        r.Bool("clipboard", "capture_images", v => c.Clipboard.CaptureImages = v);
        r.Bool("clipboard", "capture_files", v => c.Clipboard.CaptureFiles = v);
        r.Int("clipboard", "max_item_mb", v => c.Clipboard.MaxItemMb = v, 0, 1024);
        r.Int("clipboard", "max_storage_mb", v => c.Clipboard.MaxStorageMb = v, 0, 102400);
        r.Bool("clipboard", "ignore_small_images", v => c.Clipboard.IgnoreSmallImages = v);
        r.Bool("clipboard", "strip_companion_images", v => c.Clipboard.StripCompanionImages = v);
        r.String("clipboard", "app_filter_mode", v => c.Clipboard.AppFilterMode =
            v == "include" ? ClipboardAppFilterMode.Include : ClipboardAppFilterMode.Exclude, "exclude", "include");
        r.Int("clipboard", "max_count", v => c.Clipboard.MaxCount = v, 0, 100000);
        r.Int("clipboard", "retention_days", v => c.Clipboard.RetentionDays = v, 0, 3650);
        r.Bool("clipboard", "paste_on_select", v => c.Clipboard.PasteOnSelect = v);
        r.Bool("clipboard", "recognize_image_text", v => c.Clipboard.RecognizeImageText = v);
        r.Bool("clipboard", "include_captures", v => c.Clipboard.IncludeCaptures = v);
        r.String("clipboard", "paste_queue_order", v => c.Clipboard.PasteQueueOrder = v == "lifo" ? PasteQueueOrder.Lifo : PasteQueueOrder.Fifo, "fifo", "lifo");
        r.StringList("clipboard", "excluded_apps", v => c.Clipboard.ExcludedApps = v.Select(s => s.ToLowerInvariant()).Distinct().ToList());
        r.StringList("clipboard", "allowed_apps", v => c.Clipboard.AllowedApps = v.Select(s => s.ToLowerInvariant()).Distinct().ToList());
        r.StringList("clipboard", "image_excluded_apps", v => c.Clipboard.ImageExcludedApps = v.Select(s => s.ToLowerInvariant()).Distinct().ToList());

        foreach (var action in Enum.GetValues<ShortcutAction>())
        {
            r.String("shortcuts", action.Key(), v =>
            {
                // 另一平台的写法（如 macOS 的 ⌘⇧4）解析不了：跳过，保留默认值
                if (v.Length == 0 || HotkeyGesture.Parse(v) is not null) c.Shortcuts[action] = v;
            });
        }

        return issues.Count > 0 ? (null, null, issues) : (c, table, issues);
    }

    // ============================================================
    // MARK: - Write
    // ============================================================

    private static void Write(TomlTable doc, RockshotConfig c)
    {
        doc["schema_version"] = 1L;
        Set(doc, "general", "language", c.General.Language);
        Set(doc, "general", "play_sounds", c.General.PlaySounds);
        Set(doc, "general", "start_at_login", c.General.StartAtLogin);
        Set(doc, "general", "export_location", c.General.ExportLocation);

        Set(doc, "capture.naming", "screenshot_template", c.Capture.ScreenshotTemplate);
        Set(doc, "capture.screenshot", "format", c.Capture.Format.ToString().ToLowerInvariant());
        Set(doc, "capture.screenshot", "area_selection_style", c.Capture.AreaSelectionStyle == AreaSelectionStyle.Floating ? "floating" : "instant");
        Set(doc, "capture.screenshot", "show_cursor", c.Capture.ShowCursor);
        Set(doc, "capture.screenshot", "include_rockshot", c.Capture.IncludeRockshotInScreenshots);
        Set(doc, "capture.screenshot", "delayed_capture_seconds", (long)c.Capture.DelayedCaptureSeconds);
        Set(doc, "capture.screenshot", "show_magnifier_by_default", c.Capture.ShowMagnifier);
        Set(doc, "capture.screenshot", "show_shortcut_tips", c.Capture.ShowShortcutTips);
        Set(doc, "capture.screenshot", "comparison_window_shows_image_pane", c.Capture.ComparisonWindowShowsImagePane);

        Set(doc, "capture.naming", "recording_template", c.Recording.Template);
        Set(doc, "recording", "output_mode", c.Recording.Output == RecordingOutput.Gif ? "gif" : "video");
        Set(doc, "recording", "quality", c.Recording.Quality.ToString().ToLowerInvariant());
        Set(doc, "recording", "fps", (long)c.Recording.Fps);
        Set(doc, "recording", "capture_system_audio", c.Recording.SystemAudio);
        Set(doc, "recording", "capture_microphone", c.Recording.Microphone);
        Set(doc, "recording", "show_cursor", c.Recording.ShowCursor);
        Set(doc, "recording", "countdown_seconds", (long)c.Recording.CountdownSeconds);
        Set(doc, "recording", "hide_desktop_icons", c.Recording.HideDesktopIcons);

        Set(doc, "capture.ocr", "after_action", c.Ocr.AfterAction == OcrAfterAction.Window ? "window" : "copy");
        Set(doc, "capture.ocr", "window_auto_copy", c.Ocr.WindowAutoCopy);

        var enabledEngines = c.Translate.EnabledEngines.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (enabledEngines.Count == 0)
            enabledEngines = [string.IsNullOrWhiteSpace(c.Translate.SelectedEngine) ? "free:google" : c.Translate.SelectedEngine.Trim()];
        Set(doc, "capture.translate", "selected_engine", c.Translate.SelectedEngine);
        Set(doc, "capture.translate", "enabled_engines", ToTomlArray(enabledEngines));
        Set(doc, "capture.translate", "primary_language", c.Translate.PrimaryLanguage);
        Set(doc, "capture.translate", "secondary_language", c.Translate.SecondaryLanguage);
        Set(doc, "capture.translate", "target_language", c.Translate.TargetLanguage);
        Set(doc, "capture.translate", "endpoint_base_url", c.Translate.EndpointBaseUrl);
        Set(doc, "capture.translate", "endpoint_model", c.Translate.EndpointModel);
        Set(doc, "annotate", "watermark_text", c.Annotate.WatermarkText);
        Set(doc, "annotate", "last_solid_color", c.Annotate.LastSolidColor);
        Set(doc, "annotate", "last_inset_color", c.Annotate.LastInsetColor);
        Set(doc, "annotate", "show_sidebar_on_open", c.Annotate.ShowSidebarOnOpen);
        Set(doc, "annotate", "scroll_wheel_adjust_enabled", c.Annotate.ScrollWheelAdjustEnabled);
        Set(doc, "annotate", "stroke_width", c.Annotate.StrokeWidth);
        Set(doc, "annotate", "color", c.Annotate.Color);
        Set(doc, "annotate", "dash_style", c.Annotate.DashStyle);
        Set(doc, "annotate", "corner_radius", c.Annotate.CornerRadius);
        Set(doc, "annotate", "blur_intensity", (long)c.Annotate.BlurIntensity);
        Set(doc, "annotate", "font_size", c.Annotate.FontSize);
        Set(doc, "annotate", "font_bold", c.Annotate.FontBold);
        Set(doc, "annotate", "blur_style", c.Annotate.BlurStyle);
        Set(doc, "annotate", "arrow_path_style", c.Annotate.ArrowPathStyle);
        Set(doc, "annotate", "arrow_body_style", c.Annotate.ArrowBodyStyle);
        Set(doc, "annotate", "arrow_outline", c.Annotate.ArrowOutline);

        Set(doc, "capture.after.screenshot", "save", c.AfterCapture.Save);
        Set(doc, "capture.after.screenshot", "quick_access", c.AfterCapture.QuickAccess);
        Set(doc, "capture.after.screenshot", "copy_file", c.AfterCapture.CopyFile);
        Set(doc, "capture.after.screenshot", "open_annotate", c.AfterCapture.OpenAnnotate);

        Set(doc, "quick_access", "enabled", c.QuickAccess.Enabled);
        var pos = c.QuickAccess.Position.ToString();
        Set(doc, "quick_access", "position", char.ToLowerInvariant(pos[0]) + pos[1..]);
        Set(doc, "quick_access", "auto_dismiss", c.QuickAccess.AutoDismiss);
        Set(doc, "quick_access", "auto_dismiss_delay", c.QuickAccess.AutoDismissDelay);
        Set(doc, "quick_access", "pause_countdown_on_hover", c.QuickAccess.PauseCountdownOnHover);
        Set(doc, "quick_access", "pin_beautify_enabled", c.QuickAccess.PinBeautifyEnabled);
        Set(doc, "quick_access", "pin_beautify_gradient", (long)c.QuickAccess.PinBeautifyGradientIndex);

        Set(doc, "history", "enabled", c.History.Enabled);
        Set(doc, "history", "retention_days", (long)c.History.RetentionDays);
        Set(doc, "history", "max_count", (long)c.History.MaxCount);

        Set(doc, "clipboard", "enabled", c.Clipboard.Enabled);
        Set(doc, "clipboard", "capture_mode", c.Clipboard.CaptureMode switch
        {
            ClipboardCaptureMode.Light => "light",
            ClipboardCaptureMode.CollectOnly => "collectOnly",
            _ => "all",
        });
        Set(doc, "clipboard", "capture_text", c.Clipboard.CaptureText);
        Set(doc, "clipboard", "capture_images", c.Clipboard.CaptureImages);
        Set(doc, "clipboard", "capture_files", c.Clipboard.CaptureFiles);
        Set(doc, "clipboard", "max_item_mb", (long)c.Clipboard.MaxItemMb);
        Set(doc, "clipboard", "max_storage_mb", (long)c.Clipboard.MaxStorageMb);
        Set(doc, "clipboard", "ignore_small_images", c.Clipboard.IgnoreSmallImages);
        Set(doc, "clipboard", "strip_companion_images", c.Clipboard.StripCompanionImages);
        Set(doc, "clipboard", "app_filter_mode", c.Clipboard.AppFilterMode == ClipboardAppFilterMode.Include ? "include" : "exclude");
        Set(doc, "clipboard", "max_count", (long)c.Clipboard.MaxCount);
        Set(doc, "clipboard", "retention_days", (long)c.Clipboard.RetentionDays);
        Set(doc, "clipboard", "paste_on_select", c.Clipboard.PasteOnSelect);
        Set(doc, "clipboard", "recognize_image_text", c.Clipboard.RecognizeImageText);
        Set(doc, "clipboard", "include_captures", c.Clipboard.IncludeCaptures);
        Set(doc, "clipboard", "paste_queue_order", c.Clipboard.PasteQueueOrder == PasteQueueOrder.Lifo ? "lifo" : "fifo");
        Set(doc, "clipboard", "excluded_apps", ToTomlArray(c.Clipboard.ExcludedApps));
        Set(doc, "clipboard", "allowed_apps", ToTomlArray(c.Clipboard.AllowedApps));
        Set(doc, "clipboard", "image_excluded_apps", ToTomlArray(c.Clipboard.ImageExcludedApps));

        foreach (var (action, gesture) in c.Shortcuts.OrderBy(kv => kv.Key))
            Set(doc, "shortcuts", action.Key(), gesture);
    }

    private const string LegacyTranslateMigrationKey = "translate_claimed_ctrl_shift_1";

    /// <summary>一次性将旧版默认截图翻译快捷键 Alt+Shift+2 迁移到 Ctrl+Shift+1（若未冲突且尚未迁移）。</summary>
    public static bool ApplyLegacyShortcutMigrations(TomlTable doc, RockshotConfig config)
    {
        var shortcuts = Section(doc, "shortcuts", create: false);
        if (shortcuts is not null && shortcuts.TryGetValue(LegacyTranslateMigrationKey, out var done) && done is true)
            return false;

        var migrated = false;
        if (config.Shortcuts.TryGetValue(ShortcutAction.Translate, out var current)
            && string.Equals(current, "Alt+Shift+2", StringComparison.OrdinalIgnoreCase))
        {
            var claimedByOther = config.Shortcuts.Any(kv =>
                kv.Key != ShortcutAction.Translate
                && string.Equals(kv.Value, "Ctrl+Shift+1", StringComparison.OrdinalIgnoreCase));
            if (!claimedByOther)
            {
                config.Shortcuts[ShortcutAction.Translate] = "Ctrl+Shift+1";
                migrated = true;
            }
        }

        if (migrated)
            Set(doc, "shortcuts", LegacyTranslateMigrationKey, true);
        return migrated;
    }

    private static TomlArray ToTomlArray(IEnumerable<string> values)
    {
        var arr = new TomlArray();
        foreach (var v in values) arr.Add(v);
        return arr;
    }

    private static void Set(TomlTable doc, string section, string key, object value) =>
        Section(doc, section, create: true)![key] = value;

    private static TomlTable? Section(TomlTable doc, string dotted, bool create)
    {
        var current = doc;
        foreach (var part in dotted.Split('.'))
        {
            if (current.TryGetValue(part, out var next) && next is TomlTable t)
            {
                current = t;
                continue;
            }
            if (!create) return null;
            var made = new TomlTable();
            current[part] = made;
            current = made;
        }
        return current;
    }

    // ============================================================
    // MARK: - Typed reader
    // ============================================================

    private sealed class Reader(TomlTable doc, List<ConfigIssue> issues)
    {
        private bool TryGet(string section, string key, out object value)
        {
            value = null!;
            var table = Section(doc, section, create: false);
            return table is not null && table.TryGetValue(key, out value!);
        }

        private void Fail(string section, string key, string message) =>
            issues.Add(new ConfigIssue($"{section}.{key}", message));

        public void Bool(string section, string key, Action<bool> apply)
        {
            if (!TryGet(section, key, out var v)) return;
            if (v is bool b) apply(b); else Fail(section, key, "expected true or false");
        }

        public void Int(string section, string key, Action<int> apply, int min, int max)
        {
            if (!TryGet(section, key, out var v)) return;
            if (v is long l && l >= min && l <= max) apply((int)l);
            else Fail(section, key, $"expected an integer from {min} to {max}");
        }

        public void Double(string section, string key, Action<double> apply, double min, double max)
        {
            if (!TryGet(section, key, out var v)) return;
            double? d = v switch { double x => x, long l => l, _ => null };
            if (d is { } ok && ok >= min && ok <= max) apply(ok);
            else Fail(section, key, $"expected a number from {min} to {max}");
        }

        public void String(string section, string key, Action<string> apply, params string[] allowed)
        {
            if (!TryGet(section, key, out var v)) return;
            if (v is not string s) { Fail(section, key, "expected a string"); return; }
            if (allowed.Length > 0 && !allowed.Contains(s)) { Fail(section, key, $"expected one of: {string.Join(", ", allowed)}"); return; }
            apply(s);
        }

        public void StringList(string section, string key, Action<List<string>> apply)
        {
            if (!TryGet(section, key, out var v)) return;
            if (v is TomlArray arr && arr.All(x => x is string)) apply(arr.Cast<string>().ToList());
            else Fail(section, key, "expected an array of strings");
        }
    }
}

/**
 * [INPUT]: 依赖 Capture/ImageCodec、Clipboard/ClipLibrary 与 ClipboardWriter、Rockshot.Core（CaptureNaming、AppPaths、RockshotConfig）
 * [OUTPUT]: SavedCapture、PostCaptureHandler（Handle：命名 → 写文件 → 入历史 → 复制 → 快速访问 / 自动标注；SaveToExport 把临时截图移到导出目录）
 * [POS]: 截图之后的唯一路由，对应 macOS 的 after-capture 四项开关（保存、快速访问、复制、打开标注）。
 *        「保存」关闭时文件写到临时目录，仍可从快速访问卡片或资料库再保存。
 *        截图已入历史时，复制不再重复入剪贴资料库。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Media;
using System.Windows;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.App.Capture;

internal sealed record SavedCapture(string Path, CaptureResult Capture, CaptureRecord? History, bool IsTemporary);

internal sealed class PostCaptureHandler
{
    private readonly Func<RockshotConfig> config;
    private readonly AppPaths paths;
    private readonly ClipLibrary library;
    private SoundPlayer? shutter;

    /// <summary>需要展示快速访问卡片时触发。</summary>
    public event Action<SavedCapture>? QuickAccessRequested;
    /// <summary>需要自动打开标注时触发。</summary>
    public event Action<SavedCapture>? AnnotateRequested;

    public PostCaptureHandler(Func<RockshotConfig> config, AppPaths paths, ClipLibrary library)
    {
        this.config = config;
        this.paths = paths;
        this.library = library;
    }

    public string ExportDirectory
    {
        get
        {
            var target = AppPaths.ExpandHome(config().General.ExportLocation);
            try { return AppPaths.Ensure(target); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Log.Warn($"Export directory unavailable '{target}': {e.Message}");
                return paths.TempCapturesDir;
            }
        }
    }

    public string InitialExportDirectory => AppPaths.ResolveInitialDirectory(config().General.ExportLocation);

    public SavedCapture Handle(CaptureResult capture)
    {
        var started = Environment.TickCount64;
        var c = config();
        var after = c.AfterCapture;
        var dir = after.Save ? ExportDirectory : paths.TempCapturesDir;
        var path = CaptureNaming.Resolve(dir, c.Capture.ScreenshotTemplate, CaptureKind.Screenshot, DateTime.Now,
            capture.Context, ImageCodec.Extension(c.Capture.Format));
        var encoded = ImageCodec.Encode(capture.Image, c.Capture.Format);
        File.WriteAllBytes(path, encoded);
        PlayShutter();

        CaptureRecord? history = null;
        if (c.History.Enabled)
            history = library.AddCapture(path, capture.Image.PixelWidth, capture.Image.PixelHeight, isTemporary: !after.Save);

        if (after.CopyFile)
            ClipboardWriter.WriteImage(
                capture.Image,
                path,
                ingest: history is null,
                preEncodedPng: c.Capture.Format == ImageFormat.Png ? encoded : null);

        var saved = new SavedCapture(path, capture, history, !after.Save);
        if (!capture.PinImmediately && after.QuickAccess && c.QuickAccess.Enabled) QuickAccessRequested?.Invoke(saved);
        if (!capture.PinImmediately && after.OpenAnnotate) AnnotateRequested?.Invoke(saved);
        Log.Info($"Capture handled path={path} duration_ms={Environment.TickCount64 - started}");
        return saved;
    }

    /// <summary>把临时截图移到导出目录。已在导出目录则原样返回。</summary>
    public string SaveToExport(SavedCapture saved)
    {
        if (!saved.IsTemporary || !File.Exists(saved.Path)) return saved.Path;
        var c = config();
        var target = CaptureNaming.Resolve(ExportDirectory, c.Capture.ScreenshotTemplate, CaptureKind.Screenshot, DateTime.Now,
            saved.Capture.Context, Path.GetExtension(saved.Path).TrimStart('.'));
        File.Move(saved.Path, target);
        library.UpdateCachedPath(saved.Path, target);
        if (saved.History is { } h) library.Store.UpdateCapturePath(h.Id, target, isTemporary: false);
        return target;
    }

    private void PlayShutter()
    {
        if (!config().General.PlaySounds) return;
        try
        {
            if (shutter is null)
            {
                var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/shutter.wav"))?.Stream;
                if (stream is null) return;
                shutter = new SoundPlayer(stream);
                shutter.Load();
            }
            shutter.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Log.Warn($"Shutter sound failed: {e.Message}");
        }
    }
}

/**
 * [INPUT]: 依赖 System.Windows.Media.MediaPlayer、Windows.Media.SpeechSynthesis.SpeechSynthesizer（离线回退）、
 *          Translate/TranslationService（Google Neural TTS MP3 下载）、Rockshot.Core.Translate.TranslationText、Infrastructure/Log
 * [OUTPUT]: TranslationSpeechPlayer（按句分片拉取并缓存 Google Neural TTS MP3，经 WPF MediaPlayer 自然朗读，网络受阻时回退本机语音，关闭窗口自动停止）
 * [POS]: Bob 式悬浮翻译窗的语音朗读器，供各服务译文卡片「朗读」按钮与展开后原文抽屉内的「朗读原文」共用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Translate;
using Windows.Media.SpeechSynthesis;

namespace Rockshot.App.Translate;

internal sealed class TranslationSpeechPlayer : IDisposable
{
    private readonly MediaPlayer player = new();
    private CancellationTokenSource? playbackCts;
    private TaskCompletionSource<bool>? currentSegmentTcs;
    private bool disposed;

    public string? ActiveTokenId { get; private set; }
    public event Action? StateChanged;

    public TranslationSpeechPlayer()
    {
        player.MediaEnded += (_, _) => currentSegmentTcs?.TrySetResult(true);
        player.MediaFailed += (_, e) =>
        {
            Log.Warn($"TTS MediaPlayer failed: {e.ErrorException?.Message}");
            currentSegmentTcs?.TrySetResult(false);
        };
    }

    public bool IsSpeaking(string tokenId) =>
        !string.IsNullOrEmpty(ActiveTokenId) && string.Equals(ActiveTokenId, tokenId, StringComparison.Ordinal);

    public void ToggleSpeak(string tokenId, string text, string langCode)
    {
        if (disposed || string.IsNullOrWhiteSpace(text)) return;
        if (IsSpeaking(tokenId))
        {
            Stop();
            return;
        }

        Stop();
        var cts = new CancellationTokenSource();
        playbackCts = cts;
        ActiveTokenId = tokenId;
        StateChanged?.Invoke();
        _ = PlaySequenceAsync(tokenId, text, langCode, cts.Token);
    }

    public void Stop()
    {
        var hadActive = ActiveTokenId is not null;
        ActiveTokenId = null;

        if (playbackCts is { } cts)
        {
            playbackCts = null;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        currentSegmentTcs?.TrySetCanceled();
        currentSegmentTcs = null;

        try
        {
            player.Stop();
            player.Close();
        }
        catch (Exception) { }

        if (hadActive)
            StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    private async Task PlaySequenceAsync(string tokenId, string text, string langCode, CancellationToken token)
    {
        var resolvedLang = ResolveSpeechLanguage(text, langCode);
        var chunks = TranslationText.TtsChunks(text, TranslationText.TtsChunkLimit);
        var cacheDir = Path.Combine(Path.GetTempPath(), "Rockshot", "tts");
        try
        {
            Directory.CreateDirectory(cacheDir);
            PruneOldTempFiles(cacheDir);

            foreach (var chunk in chunks)
            {
                if (token.IsCancellationRequested || disposed) break;
                var audioPath = await EnsureAudioFileAsync(cacheDir, chunk, resolvedLang, token);
                if (audioPath is null || token.IsCancellationRequested || disposed) break;
                await PlaySingleFileAsync(audioPath, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Warn($"TTS playback aborted: {ex.Message}");
        }
        finally
        {
            if (string.Equals(ActiveTokenId, tokenId, StringComparison.Ordinal))
            {
                ActiveTokenId = null;
                try { player.Close(); } catch (Exception) { }
                StateChanged?.Invoke();
            }
        }
    }

    private static string ResolveSpeechLanguage(string text, string langCode)
    {
        if (!string.IsNullOrWhiteSpace(langCode) && !langCode.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return TranslationText.GoogleCode(langCode);
        if (TranslationText.IsPredominantlyLanguage("zh-CN", text)) return "zh-CN";
        if (TranslationText.IsPredominantlyLanguage("ja", text)) return "ja";
        if (TranslationText.IsPredominantlyLanguage("ko", text)) return "ko";
        if (TranslationText.IsPredominantlyLanguage("ru", text)) return "ru";
        return "en";
    }

    private static async Task<string?> EnsureAudioFileAsync(string cacheDir, string chunk, string langCode, CancellationToken token)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{langCode}:{chunk}")))[..20].ToLowerInvariant();
        var mp3Path = Path.Combine(cacheDir, $"tts-{hash}.mp3");
        if (File.Exists(mp3Path) && new FileInfo(mp3Path).Length > 64)
            return mp3Path;

        try
        {
            var bytes = await TranslationService.DownloadGoogleTtsMp3Async(chunk, langCode, token);
            if (bytes.Length > 64)
            {
                var tmp = mp3Path + ".tmp";
                await File.WriteAllBytesAsync(tmp, bytes, token);
                File.Move(tmp, mp3Path, overwrite: true);
                return mp3Path;
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Warn($"Google Neural TTS failed, falling back to Windows SpeechSynthesizer: {ex.Message}");
        }

        var wavPath = Path.Combine(cacheDir, $"tts-{hash}.wav");
        if (File.Exists(wavPath) && new FileInfo(wavPath).Length > 64)
            return wavPath;

        try
        {
            using var synth = new SpeechSynthesizer();
            var matchVoice = SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => v.Language.StartsWith(langCode, StringComparison.OrdinalIgnoreCase))
                ?? SpeechSynthesizer.AllVoices
                    .FirstOrDefault(v => v.Language.StartsWith(langCode.Split('-')[0], StringComparison.OrdinalIgnoreCase));
            if (matchVoice is not null)
                synth.Voice = matchVoice;

            using var stream = await synth.SynthesizeTextToStreamAsync(chunk);
            using var netStream = stream.AsStreamForRead();
            var tmpWav = wavPath + ".tmp";
            await using (var fs = File.Create(tmpWav))
            {
                await netStream.CopyToAsync(fs, token);
            }
            File.Move(tmpWav, wavPath, overwrite: true);
            return wavPath;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Warn($"Local SpeechSynthesizer fallback failed: {ex.Message}");
            return null;
        }
    }

    private async Task PlaySingleFileAsync(string audioPath, CancellationToken token)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        currentSegmentTcs = tcs;
        await using var reg = token.Register(() => tcs.TrySetCanceled(token));

        player.Open(new Uri(audioPath, UriKind.Absolute));
        player.Play();
        await tcs.Task;
    }

    private static void PruneOldTempFiles(string dir)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("tts-*");
            if (files.Length <= 48) return;
            foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(32))
            {
                try { old.Delete(); } catch (IOException) { }
            }
        }
        catch (Exception) { }
    }
}

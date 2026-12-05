/**
 * [INPUT]: 依赖 Rockshot.Core.Storage.AppPaths 的 LogsDir
 * [OUTPUT]: Log（Info / Warn / Error，按天滚动的文本日志）
 * [POS]: 应用层唯一的日志出口。禁止 Console.WriteLine 与 Debug.WriteLine 散落各处。
 *        日志带 duration_ms 时可直接量出截图链路耗时。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.App.Infrastructure;

internal static class Log
{
    private static readonly Lock Gate = new();
    private static string? dir;

    public static void Initialize(string logsDir)
    {
        dir = logsDir;
        // 只保留 14 天
        foreach (var f in Directory.EnumerateFiles(logsDir, "rockshot-*.log"))
            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) TryDelete(f);
    }

    public static string? CurrentFile => dir is null ? null : Path.Combine(dir, $"rockshot-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) =>
        Write("ERROR", e is null ? message : $"{message}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");

    private static void Write(string level, string message)
    {
        var file = CurrentFile;
        if (file is null) return;
        lock (Gate)
        {
            try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}"); }
            catch (IOException) { }
        }
    }

    private static void TryDelete(string f)
    {
        try { File.Delete(f); } catch (IOException) { }
    }
}

/**
 * [INPUT]: 依赖 Velopack（安装/卸载钩子）、Capture/ScreenGrabber 与 ImageCodec（无界面截图）、Infrastructure/Native、
 *          Shell/SystemIntegration（卸载时注销开机启动与 rockshot://）、Rockshot.Core.Input.DeepLink
 * [OUTPUT]: Program.Main（启动分派）、LaunchOptions、SingleInstance（Mutex + 命名管道转发参数）
 * [POS]: 进程入口。顺序固定：Velopack 钩子 → 无界面命令 → 单实例检查 → WPF App。
 *        命令行：
 *          Rockshot.exe                          正常启动（已在运行时打开设置）
 *          Rockshot.exe --background             开机启动，不弹引导
 *          Rockshot.exe --clipboard              打开剪贴板面板
 *          Rockshot.exe capture fullscreen -o x  不启动界面，截全屏写到 x（CI 与脚本用）
 *          Rockshot.exe capture area|ocr|...     与 rockshot://capture/area 等价，交给运行中的实例（路由见 Core DeepLink）
 *          Rockshot.exe rockshot://record/screen 浏览器打开链接时系统这样调用
 *          Rockshot.exe version | help           打印版本或用法到父控制台
 *          Rockshot.exe --selftest <dir>         独立数据目录跑自检，截图与 results.json 写到 dir
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.IO.Pipes;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Input;
using Velopack;

namespace Rockshot.App;

internal sealed record LaunchOptions(bool Background, string? SelfTestDir, string[] Args);

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                StartupRegistration.Set(false);
                UrlProtocol.Remove();
            })
            .Run();

        switch (args.FirstOrDefault())
        {
            case "capture" when args.Contains("-o"): return HeadlessCapture(args);
            case "version" or "--version" or "-v": return Print(AppInfo.Version);
            case "help" or "--help" or "-h" or "/?": return Print(Usage);
        }
        if (args.Length > 0 && !args[0].StartsWith("--") && DeepLink.FromArgs(args) is null)
        {
            Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
            Console.Error.WriteLine($"Unknown command: {string.Join(' ', args)}\n\n{Usage}");
            return 2;
        }

        string? selfTest = null;
        var selfIndex = Array.IndexOf(args, "--selftest");
        if (selfIndex >= 0)
        {
            selfTest = Path.GetFullPath(args.ElementAtOrDefault(selfIndex + 1) ?? "selftest");
            Directory.CreateDirectory(selfTest);
            // 自检用独立数据目录与配置，不碰用户数据
            Environment.SetEnvironmentVariable("ROCKSHOT_DATA_DIR", Path.Combine(selfTest, "data"));
            Environment.SetEnvironmentVariable("ROCKSHOT_CONFIG", Path.Combine(selfTest, "data", "config.toml"));
        }
        else if (!SingleInstance.TryAcquire())
        {
            SingleInstance.Forward(args);
            return 0;
        }

        var app = new App(new LaunchOptions(args.Contains("--background"), selfTest, args));
        return app.Run();
    }

    private const string Usage = """
        Usage: Rockshot <command>

          capture area|fullscreen|window|repeat-area|delayed|scrolling|ocr|translate
          capture fullscreen -o <file.png|jpg|webp>   capture without the UI and exit
          record                                      start or stop screen recording
          open annotate|clipboard|combine|slicer|bento [--file <path>]...
          tools pick-color|measure
          settings [general|capture|quick-access|clipboard|shortcuts|advanced|about]
          rockshot://<route>                          same routes as the macOS app
          version | help
        """;

    /// <summary>WinExe 没有自己的控制台：挂到父进程（cmd、PowerShell）的控制台再输出。</summary>
    private static int Print(string text)
    {
        Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
        Console.WriteLine(text);
        return 0;
    }

    /// <summary>capture fullscreen -o out.png：一次截取全部显示器，返回 0 表示成功。</summary>
    private static int HeadlessCapture(string[] args)
    {
        Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
        var outIndex = Array.IndexOf(args, "-o");
        var output = outIndex >= 0 ? args.ElementAtOrDefault(outIndex + 1) : null;
        if (args.ElementAtOrDefault(1) != "fullscreen" || output is null)
        {
            Console.Error.WriteLine("usage: Rockshot capture fullscreen -o <file.png|jpg|webp>");
            return 2;
        }
        try
        {
            var screen = ScreenGrabber.Grab(includeCursor: false);
            var bytes = ImageCodec.Encode(screen.Bitmap, ImageCodec.FormatFor(output));
            File.WriteAllBytes(Path.GetFullPath(output), bytes);
            Console.WriteLine($"{screen.Bounds.Width}x{screen.Bounds.Height} {output}");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}

internal static class SingleInstance
{
    private const string Name = "ai.qiaomu.rockshot";
    private static Mutex? mutex;

    public static bool TryAcquire()
    {
        mutex = new Mutex(true, $"Local\\{Name}", out var created);
        return created;
    }

    /// <summary>把参数交给已运行的实例；一行一个参数。</summary>
    public static void Forward(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            pipe.Connect(2000);
            using var writer = new StreamWriter(pipe);
            writer.Write(string.Join("\n", args));
        }
        catch (Exception e)
        {
            Log.Warn($"Forward to running instance failed: {e.Message}");
        }
    }

    public static void Listen(Action<string[]> onArgs)
    {
        new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe);
                    var text = reader.ReadToEnd();
                    onArgs(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception e)
                {
                    Log.Warn($"Single-instance pipe error: {e.Message}");
                    Thread.Sleep(1000);
                }
            }
        }) { IsBackground = true, Name = "SingleInstancePipe" }.Start();
    }
}

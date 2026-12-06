/**
 * [INPUT]: 依赖 Shell/AppServices 与 AppController、Theme/Palette、Diagnostics/SelfTest、Infrastructure/Log
 * [OUTPUT]: App（WPF Application：装配服务、启动控制器、接收第二实例参数、全局异常记录）
 * [POS]: WPF 生命周期的宿主。Program.Main 决定启动方式后创建它；它只负责装配与关闭，不含业务。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Threading;
using Rockshot.App.Diagnostics;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.Core.Input;
using Rockshot.Core.Storage;

namespace Rockshot.App;

public partial class App : Application
{
    private readonly LaunchOptions options;
    private AppServices? services;
    private AppController? controller;

    internal App(LaunchOptions options)
    {
        this.options = options;
        InitializeComponent();
        DispatcherUnhandledException += OnUnhandled;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Palette.FollowSystem();
        services = new AppServices(AppPaths.Default());
        controller = new AppController(services);

        if (options.SelfTestDir is { } dir)
        {
            _ = RunSelfTestAsync(dir);
            return;
        }
        controller.Start(options.Background);
        UrlProtocol.Ensure();
        if (DeepLink.FromArgs(options.Args) is { } link) controller.Open(link);
        SingleInstance.Listen(args => Dispatcher.BeginInvoke(() => controller.HandleExternalArgs(args)));
    }

    private async Task RunSelfTestAsync(string dir)
    {
        var code = await new SelfTest(services!, controller!, dir).RunAsync();
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        controller?.Stop();
        services?.Dispose();
        Log.Info("Rockshot exited");
        base.OnExit(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }
}

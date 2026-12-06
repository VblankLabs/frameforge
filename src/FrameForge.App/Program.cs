using System.Runtime.InteropServices;
using Avalonia;
using FrameForge.Core.Diagnostics;
using FrameForge.Media;

namespace FrameForge.App;

internal static class Program
{
    public static string[] LaunchArgs { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static void Main(string[] args)
    {
        LaunchArgs = args;
        AppLogger.Initialize();

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                AppLogger.Error("Unhandled AppDomain exception", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLogger.Error("Unobserved Task exception", e.Exception);
            e.SetObserved();
        };

        try
        {
            NativeLibraryResolver.Initialize();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Fatal startup/runtime crash", ex);
            ShowFatalDialog(ex);
            Environment.ExitCode = 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                // Prefer native WGL OpenGL for seamless libmpv mpv_render_context interop on RTX/GPU,
                // with safe fallbacks to ANGLE EGL and Software.
                RenderingMode = [Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
            })
            .LogToTrace();

    private static void ShowFatalDialog(Exception ex)
    {
        var msg = $"FrameForge encontró un error inesperado y debe cerrarse.\n\n{ex.Message}\n\nRegistro guardado en:\n{AppLogger.CurrentLogPath}";
        if (OperatingSystem.IsWindows())
        {
            try { MessageBoxW(nint.Zero, msg, "FrameForge — Error", 0x00000010); } catch { }
        }
        else
        {
            Console.Error.WriteLine(msg);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);
}

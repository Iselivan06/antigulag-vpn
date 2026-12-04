using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace AntiGulag.UI;

public partial class App : Application
{
    private Window? _window;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public App()
    {
        InitializeComponent();

        UnhandledException += (_, e) =>
        {
            LogAndShowCrash("WinUI UnhandledException", e.Exception?.ToString() ?? e.Message);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogAndShowCrash("AppDomain UnhandledException", e.ExceptionObject?.ToString() ?? "Unknown error");
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            LogAndShowCrash("OnLaunched Exception", ex.ToString());
            throw;
        }
    }

    private static void LogAndShowCrash(string source, string details)
    {
        try
        {
            var dir = @"C:\ProgramData\AntiGulag";
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Combine(dir, "ui-crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{details}");
        }
        catch
        {
        }

        MessageBoxW(IntPtr.Zero, details, $"Anti-Gulag — {source}", 0x10);
    }
}
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace UPCD.App;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLogger.Write("WPF dispatcher exception", e.Exception);
        e.Handled = true;
        MessageBox.Show(
            "An unexpected error occurred. Universal PC Doctor is still running where possible. Details were saved to the UPCD crash log.",
            "Universal PC Doctor",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            CrashLogger.Write("AppDomain unhandled exception (terminating: " + e.IsTerminating + ")", exception);
        else
            CrashLogger.Write("AppDomain unhandled exception (terminating: " + e.IsTerminating + ")", new Exception(e.ExceptionObject?.ToString() ?? "Unknown fatal error"));
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLogger.Write("Unobserved task exception", e.Exception);
        e.SetObserved();
    }
}

internal static class CrashLogger
{
    public static void Write(string source, Exception exception)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UPCD", "Logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "crash-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
            var entry = new StringBuilder()
                .AppendLine("[" + DateTime.Now.ToString("O") + "] " + source)
                .AppendLine(exception.ToString())
                .AppendLine(new string('-', 80))
                .ToString();
            File.AppendAllText(path, entry, Encoding.UTF8);
        }
        catch
        {
            // Diagnostics must never crash the application while trying to log an error.
        }
    }
}

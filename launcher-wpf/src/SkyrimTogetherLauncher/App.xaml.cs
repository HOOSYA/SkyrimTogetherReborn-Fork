using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SkyrimTogetherLauncher.Services;

namespace SkyrimTogetherLauncher;

public partial class App : Application
{
    // Lets the Nexus website's "Mod Manager Download" button hand a short-lived download token
    // straight to us instead of free accounts being stuck with manual downloads.
    private const string NxmPipeName = "SkyrimTogetherLauncher.NxmPipe";
    private const string SingleInstanceMutexName = "SkyrimTogetherLauncher.SingleInstance";

    private static Mutex? s_instanceMutex;

    public static string? PendingNxmLink { get; private set; }

    public static event Action<string>? NxmLinkReceived;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        RegisterNxmProtocolHandler();

        var nxmArg = e.Args.FirstOrDefault(a => a.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase));

        // A second instance only ever happens because the user clicked an nxm:// link while we
        // were already running - hand it to the running instance over a pipe and exit quietly.
        s_instanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            if (nxmArg is not null)
                ForwardNxmLinkToRunningInstance(nxmArg);
            Shutdown();
            return;
        }

        StartNxmPipeServer();
        PendingNxmLink = nxmArg;
    }

    /// <summary>
    /// Associates the nxm:// scheme with this exe under HKCU, which needs no admin rights and
    /// takes effect immediately for the current user. Re-running this is cheap and idempotent,
    /// so we just do it on every startup instead of tracking whether it already happened.
    /// </summary>
    private static void RegisterNxmProtocolHandler()
    {
        try
        {
            var exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath))
                return;

            using var nxmKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\nxm");
            nxmKey.SetValue("", "URL:Nexus Mod Manager Protocol");
            nxmKey.SetValue("URL Protocol", "");

            using var iconKey = nxmKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue("", $"\"{exePath}\",0");

            using var commandKey = nxmKey.CreateSubKey(@"shell\open\command");
            var desiredCommand = $"\"{exePath}\" \"%1\"";
            if (!string.Equals(commandKey.GetValue("") as string, desiredCommand, StringComparison.Ordinal))
                commandKey.SetValue("", desiredCommand);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Best-effort: nxm:// links just won't auto-launch us if this fails, the rest of the
            // launcher works fine either way.
        }
    }

    private static void ForwardNxmLinkToRunningInstance(string nxmUrl)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", NxmPipeName, PipeDirection.Out);
            client.Connect(2000);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(nxmUrl);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
        }
    }

    private static void StartNxmPipeServer()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(NxmPipeName, PipeDirection.In);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line))
                        Current.Dispatcher.Invoke(() => NxmLinkReceived?.Invoke(line));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                }
            }
        });
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        DiagnosticsService.LogException(e.Exception, "UI thread exception");
        MessageBox.Show($"Произошла ошибка: {e.Exception.Message}", "SkyrimX Coop", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    // Background-thread exceptions (e.g. from the nxm pipe server's Task.Run loop) never reach
    // DispatcherUnhandledException above - without this they'd crash the whole app silently.
    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            DiagnosticsService.LogException(ex, "Unhandled background exception");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        DiagnosticsService.LogException(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }
}

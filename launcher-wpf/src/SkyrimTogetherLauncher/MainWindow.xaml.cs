using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkyrimTogetherLauncher.ViewModels;

namespace SkyrimTogetherLauncher;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private const string NexusSkyrimSeModsUrl = "https://www.nexusmods.com/games/skyrimspecialedition/mods";
    private const string WebView2RuntimeDownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    public MainWindow()
    {
        InitializeComponent();
        var viewModel = new MainViewModel();
        DataContext = viewModel;

        App.NxmLinkReceived += viewModel.HandleNxmLink;
        Closed += (_, _) => App.NxmLinkReceived -= viewModel.HandleNxmLink;

        if (App.PendingNxmLink is { } pendingLink)
            Loaded += (_, _) => viewModel.HandleNxmLink(pendingLink);

        _ = InitializeNexusBrowserAsync();
    }

    /// <summary>
    /// The embedded Nexus browser needs its own writable profile folder - without one explicitly
    /// set, WebView2 defaults to a folder next to the exe, which breaks for a self-contained
    /// single-file publish (no writable folder of its own next to a read-only Program Files copy).
    /// </summary>
    private async Task InitializeNexusBrowserAsync()
    {
        try
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SkyrimTogetherLauncher", "WebView2");
            NexusBrowser.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = userDataFolder };
            await NexusBrowser.EnsureCoreWebView2Async();

            // Nexus hands off to an nxm:// link when "Mod Manager Download" is clicked - WebView2
            // has no idea what that scheme is, so cancel its navigation and hand the link to
            // Windows ourselves. That routes through the nxm:// handler this app already
            // registers (see App.xaml.cs) and lands right back on this same running instance,
            // exactly like a click from any other browser.
            NexusBrowser.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("nxm:", StringComparison.OrdinalIgnoreCase))
                    return;

                e.Cancel = true;
                try
                {
                    Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
                }
                catch (Win32Exception) { }
            };

            // Pop-ups (image previews, "report" links, etc.) open in the same pane - we have no
            // window chrome to host a second one.
            NexusBrowser.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                NexusBrowser.CoreWebView2.Navigate(e.Uri);
            };

            NexusBrowser.Source = new Uri(NexusSkyrimSeModsUrl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            NexusBrowser.Visibility = Visibility.Collapsed;
            NexusFallbackPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnNexusBackClick(object sender, RoutedEventArgs e)
    {
        if (NexusBrowser.CoreWebView2 is not null && NexusBrowser.CanGoBack)
            NexusBrowser.GoBack();
    }

    private void OnNexusForwardClick(object sender, RoutedEventArgs e)
    {
        if (NexusBrowser.CoreWebView2 is not null && NexusBrowser.CanGoForward)
            NexusBrowser.GoForward();
    }

    private void OnNexusReloadClick(object sender, RoutedEventArgs e) => NexusBrowser.CoreWebView2?.Reload();

    private void OnNexusHomeClick(object sender, RoutedEventArgs e) => NexusBrowser.CoreWebView2?.Navigate(NexusSkyrimSeModsUrl);

    private void OnDownloadWebView2Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(WebView2RuntimeDownloadUrl) { UseShellExecute = true });

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var preference = DwmwcpRound;
        try
        {
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        SystemCommands.CloseWindow(this);
}

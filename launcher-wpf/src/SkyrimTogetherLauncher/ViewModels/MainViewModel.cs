using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkyrimTogetherLauncher.Models;
using SkyrimTogetherLauncher.Services;

namespace SkyrimTogetherLauncher.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public const string CurrentVersion = "0.1.0";
    private const string RepoOwnerSlashName = "HOOSYA/SkyrimTogetherReborn-Fork";
    private const string LauncherTagPrefix = "launcher-v";
    private const string StrTagPrefix = "str-v";

    private readonly LauncherSettings _settings;
    private readonly DependencyInstaller _dependencyInstaller = new();
    private readonly VpsRelayChecker _vpsChecker = new();
    private readonly GitHubUpdateChecker _updateChecker = new();
    private readonly SelfUpdater _selfUpdater = new();
    private readonly DispatcherTimer _pollTimer;

    private ServerManager? _serverManager;
    private ReleaseInfo? _pendingRelease;

    [ObservableProperty]
    private int selectedTab;

    [ObservableProperty]
    private string? gameRoot;

    [ObservableProperty]
    private string statusMessage = "Готов.";

    [ObservableProperty]
    private double installProgress;

    [ObservableProperty]
    private bool isInstalling;

    [ObservableProperty]
    private bool isSkseInstalled;

    [ObservableProperty]
    private bool isStrInstalled;

    [ObservableProperty]
    private bool isServerRunning;

    [ObservableProperty]
    private string logText = "";

    [ObservableProperty]
    private string vpsHost;

    [ObservableProperty]
    private int vpsPort;

    [ObservableProperty]
    private string? vpsPassword;

    [ObservableProperty]
    private string vpsStatus = "";

    [ObservableProperty]
    private bool isUpdateAvailable;

    [ObservableProperty]
    private string? latestVersion;

    [ObservableProperty]
    private bool isUpdating;

    [ObservableProperty]
    private double updateProgress;

    [ObservableProperty]
    private string updateStatus = "";

    public MainViewModel()
    {
        SelfUpdater.CleanupPreviousUpdate();

        _settings = LauncherSettings.Load();
        gameRoot = _settings.GameRoot;
        vpsHost = _settings.VpsHost;
        vpsPort = _settings.VpsPort;

        RefreshDependencyState();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += (_, _) => Poll();
        _pollTimer.Start();

        _ = CheckForUpdatesAsync();
    }

    private void Poll()
    {
        if (_serverManager is null)
            return;

        IsServerRunning = _serverManager.IsRunning();
        LogText = _serverManager.TailLog();
    }

    partial void OnGameRootChanged(string? value)
    {
        _settings.GameRoot = value;
        _settings.Save();
        _serverManager = value is not null ? new ServerManager(value) : null;
        RefreshDependencyState();
    }

    private void RefreshDependencyState()
    {
        if (string.IsNullOrWhiteSpace(GameRoot) || !Directory.Exists(GameRoot))
        {
            IsSkseInstalled = false;
            IsStrInstalled = false;
            return;
        }

        IsSkseInstalled = DependencyInstaller.IsSkseInstalled(GameRoot);
        IsStrInstalled = DependencyInstaller.IsStrInstalled(GameRoot);
        _serverManager = new ServerManager(GameRoot);
    }

    [RelayCommand]
    private void LocateGame()
    {
        GameRoot = SteamLocator.FindSkyrimSpecialEdition();
        StatusMessage = GameRoot is not null
            ? $"Найдено: {GameRoot}"
            : "Не нашёл Skyrim Special Edition в библиотеках Steam. Укажи папку вручную.";
    }

    [RelayCommand]
    private void BrowseGameFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Выбери папку с установленной Skyrim Special Edition" };
        if (dialog.ShowDialog() == true)
            GameRoot = dialog.FolderName;
    }

    [RelayCommand]
    private async Task InstallStrAsync()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        IsInstalling = true;
        StatusMessage = "Ищу последнюю сборку нашего форка...";
        try
        {
            var release = await _updateChecker.GetLatestReleaseByTagPrefixAsync(RepoOwnerSlashName, StrTagPrefix, CancellationToken.None);
            var asset = release?.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (asset is null)
            {
                StatusMessage = "Не нашёл готовую сборку в релизах форка — собери и опубликуй str-v* релиз.";
                return;
            }

            StatusMessage = $"Скачиваю нашу сборку {release!.TagName}...";
            var progress = new Progress<double>(p => InstallProgress = p);
            await _dependencyInstaller.InstallStrAsync(GameRoot, asset.DownloadUrl, progress, CancellationToken.None);
            StatusMessage = $"SkyrimX Coop ({release.TagName}) установлен.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            StatusMessage = $"Не удалось установить: {ex.Message}";
        }
        finally
        {
            IsInstalling = false;
            RefreshDependencyState();
        }
    }

    [RelayCommand]
    private void OpenSkseDownloadPage()
    {
        DependencyInstaller.OpenSkseDownloadPage();
        StatusMessage = "Скачай архив SKSE со страницы в браузере, затем нажми «Установить SKSE из файла».";
    }

    [RelayCommand]
    private void InstallSkseFromFile(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(GameRoot) || string.IsNullOrWhiteSpace(archivePath))
            return;

        try
        {
            _dependencyInstaller.InstallSkseFromArchive(archivePath, GameRoot);
            StatusMessage = "SKSE установлен.";
        }
        catch (IOException ex)
        {
            StatusMessage = $"Не удалось установить SKSE: {ex.Message}";
        }
        finally
        {
            RefreshDependencyState();
        }
    }

    [RelayCommand]
    private void StartServer() => _serverManager?.Start();

    [RelayCommand]
    private void StopServer() => _serverManager?.Stop();

    [RelayCommand]
    private void OpenVpsInstructions()
    {
        var window = new VpsInstructionsWindow(VpsHost, VpsPort == 0 ? 10578 : VpsPort)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        window.ShowDialog();
    }

    /// <summary>
    /// Resolves the game folder, falling back to a Steam library scan and finally a manual
    /// folder picker, before launching. Nothing on the Play tab asks for the path up front.
    /// </summary>
    [RelayCommand]
    private void Play()
    {
        if (string.IsNullOrWhiteSpace(GameRoot) || !File.Exists(Path.Combine(GameRoot, "SkyrimSE.exe")))
            GameRoot = SteamLocator.FindSkyrimSpecialEdition();

        if (string.IsNullOrWhiteSpace(GameRoot) || !File.Exists(Path.Combine(GameRoot, "SkyrimSE.exe")))
        {
            var dialog = new OpenFolderDialog { Title = "Не нашёл Skyrim Special Edition — укажи папку игры вручную" };
            if (dialog.ShowDialog() != true)
            {
                StatusMessage = "Нужна папка с установленной игрой, чтобы запустить.";
                return;
            }

            if (!File.Exists(Path.Combine(dialog.FolderName, "SkyrimSE.exe")))
            {
                StatusMessage = "В этой папке нет SkyrimSE.exe — выбери правильную папку установки.";
                return;
            }

            GameRoot = dialog.FolderName;
        }

        var exePath = Path.Combine(GameRoot, "SkyrimTogetherReborn", "SkyrimTogether.exe");
        if (!File.Exists(exePath))
        {
            StatusMessage = "SkyrimTogether.exe не найден — сначала установи мод в Настройках.";
            SelectedTab = 2;
            return;
        }

        Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = Path.GetDirectoryName(exePath), UseShellExecute = true });
    }

    [RelayCommand]
    private async Task CheckVpsAsync()
    {
        if (string.IsNullOrWhiteSpace(VpsPassword))
        {
            VpsStatus = "Введи пароль от VPS.";
            return;
        }

        VpsStatus = "Проверяю...";
        try
        {
            VpsStatus = await _vpsChecker.CheckAsync(VpsHost, VpsPort, "root", VpsPassword, CancellationToken.None);
            _settings.VpsHost = VpsHost;
            _settings.VpsPort = VpsPort;
            _settings.Save();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            VpsStatus = $"Ошибка подключения: {ex.Message}";
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var release = await _updateChecker.GetLatestReleaseByTagPrefixAsync(RepoOwnerSlashName, LauncherTagPrefix, CancellationToken.None);
            if (release is null || !GitHubUpdateChecker.IsNewer(CurrentVersion, release.TagName, LauncherTagPrefix))
                return;

            _pendingRelease = release;
            LatestVersion = release.TagName[LauncherTagPrefix.Length..];
            IsUpdateAvailable = true;
        }
        catch (HttpRequestException) { }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_pendingRelease is null)
            return;

        var asset = _pendingRelease.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            UpdateStatus = "В релизе не нашлось .zip с билдом.";
            return;
        }

        IsUpdating = true;
        UpdateStatus = "Скачиваю обновление...";
        try
        {
            var progress = new Progress<double>(p =>
            {
                UpdateProgress = p;
                UpdateStatus = $"Скачиваю обновление... {p:P0}";
            });

            await _selfUpdater.ApplyUpdateAsync(asset.DownloadUrl, progress, CancellationToken.None);

            IsUpdateAvailable = false;
            UpdateStatus = "Обновление установлено. Применится при следующем запуске — можешь продолжать пользоваться лаунчером сейчас.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            UpdateStatus = $"Не удалось обновить: {ex.Message}";
        }
        finally
        {
            IsUpdating = false;
        }
    }
}

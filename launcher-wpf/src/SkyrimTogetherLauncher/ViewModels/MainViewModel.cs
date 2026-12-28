using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyrimTogetherLauncher.Models;
using SkyrimTogetherLauncher.Services;

namespace SkyrimTogetherLauncher.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly LauncherSettings _settings;
    private readonly DependencyInstaller _dependencyInstaller = new();
    private readonly VpsRelayChecker _vpsChecker = new();
    private readonly DispatcherTimer _pollTimer;

    private ServerManager? _serverManager;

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

    public MainViewModel()
    {
        _settings = LauncherSettings.Load();
        gameRoot = _settings.GameRoot ?? SteamLocator.FindSkyrimSpecialEdition();
        vpsHost = _settings.VpsHost;
        vpsPort = _settings.VpsPort;

        RefreshDependencyState();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += (_, _) => Poll();
        _pollTimer.Start();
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
    private async Task InstallStrAsync()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        IsInstalling = true;
        StatusMessage = "Скачиваю Skyrim Together Reborn...";
        try
        {
            var progress = new Progress<double>(p => InstallProgress = p);
            await _dependencyInstaller.InstallStrAsync(GameRoot, DependencyInstaller.DefaultStrReleaseZipUrl, progress, CancellationToken.None);
            StatusMessage = "Skyrim Together Reborn установлен.";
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
    private void Play()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
            return;

        var exePath = Path.Combine(GameRoot, "SkyrimTogetherReborn", "SkyrimTogether.exe");
        if (!File.Exists(exePath))
        {
            StatusMessage = "SkyrimTogether.exe не найден — сначала установи мод.";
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
}

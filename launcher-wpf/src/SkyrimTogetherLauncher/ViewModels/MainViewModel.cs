using System.Collections.ObjectModel;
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
    public const string CurrentVersion = "0.2.2";
    private const string RepoOwnerSlashName = "HOOSYA/SkyrimTogetherReborn-Fork";
    private const string LauncherTagPrefix = "launcher-v";
    private const string StrTagPrefix = "skyrimx-v";

    private readonly LauncherSettings _settings;
    private readonly DependencyInstaller _dependencyInstaller = new();
    private readonly VpsRelayChecker _vpsChecker = new();
    private readonly GitHubUpdateChecker _updateChecker = new();
    private readonly SelfUpdater _selfUpdater = new();
    private readonly NexusApiClient _nexusClient = new();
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

    [ObservableProperty]
    private string? nexusApiKey;

    [ObservableProperty]
    private bool isNexusConnected;

    [ObservableProperty]
    private bool isNexusPremium;

    [ObservableProperty]
    private string? nexusUserName;

    [ObservableProperty]
    private bool isEditingNexusKey = true;

    [ObservableProperty]
    private string modsStatus = "Введи свой API-ключ Nexus (бесплатный, из настроек аккаунта), чтобы увидеть моды.";

    [ObservableProperty]
    private bool isLoadingMods;

    [ObservableProperty]
    private NexusMod? selectedMod;

    public ObservableCollection<NexusMod> Mods { get; } = [];
    public ObservableCollection<NexusFile> SelectedModFiles { get; } = [];

    public MainViewModel()
    {
        SelfUpdater.CleanupPreviousUpdate();

        _settings = LauncherSettings.Load();
        gameRoot = _settings.GameRoot;
        vpsHost = _settings.VpsHost;
        vpsPort = _settings.VpsPort;
        nexusApiKey = _settings.NexusApiKey;
        _nexusClient.ApiKey = nexusApiKey;

        RefreshDependencyState();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += (_, _) => Poll();
        _pollTimer.Start();

        _ = CheckForUpdatesAsync();

        if (!string.IsNullOrWhiteSpace(NexusApiKey))
            _ = ConnectNexusAsync();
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

        if (Process.GetProcessesByName("SkyrimTogether").Length > 0 || Process.GetProcessesByName("SkyrimSE").Length > 0)
        {
            StatusMessage = "Сначала закрой игру — иначе Windows не даст перезаписать файлы, которые она использует.";
            return;
        }

        IsInstalling = true;
        StatusMessage = "Ищу последнюю сборку нашего форка...";
        try
        {
            if (_serverManager?.IsRunning() == true)
            {
                StatusMessage = "Останавливаю сервер перед обновлением...";
                _serverManager.Stop();
                // Windows keeps the exe's file handle open briefly after the process exits.
                for (var i = 0; i < 20 && _serverManager.IsRunning(); i++)
                    await Task.Delay(100, cancellationToken: CancellationToken.None);
            }

            var release = await _updateChecker.GetLatestReleaseByTagPrefixAsync(RepoOwnerSlashName, StrTagPrefix, CancellationToken.None);
            var asset = release?.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (asset is null)
            {
                StatusMessage = "Не нашёл готовую сборку в релизах форка — собери и опубликуй skyrimx-v* релиз.";
                return;
            }

            StatusMessage = $"Скачиваю нашу сборку {release!.TagName}...";
            var progress = new Progress<double>(p => InstallProgress = p);
            await _dependencyInstaller.InstallStrAsync(GameRoot, asset.DownloadUrl, progress, CancellationToken.None);
            StatusMessage = $"SkyrimX Coop ({release.TagName}) установлен.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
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
    private void InstallSkseFromFile()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        var dialog = new OpenFileDialog { Title = "Выбери скачанный архив SKSE", Filter = "Архивы (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar" };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            _dependencyInstaller.InstallSkseFromArchive(dialog.FileName, GameRoot);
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
    private void StartServer()
    {
        try
        {
            _serverManager?.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusMessage = $"Не удалось запустить сервер: {ex.Message}";
        }
    }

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

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var release = await _updateChecker.GetLatestReleaseByTagPrefixAsync(RepoOwnerSlashName, LauncherTagPrefix, CancellationToken.None);
            if (release is null || !GitHubUpdateChecker.IsNewer(CurrentVersion, release.TagName, LauncherTagPrefix))
            {
                IsUpdateAvailable = false;
                return;
            }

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

    [RelayCommand]
    private void ChangeNexusKey() => IsEditingNexusKey = true;

    [RelayCommand]
    private async Task ConnectNexusAsync()
    {
        if (string.IsNullOrWhiteSpace(NexusApiKey))
        {
            ModsStatus = "Введи API-ключ.";
            return;
        }

        ModsStatus = "Проверяю ключ...";
        _nexusClient.ApiKey = NexusApiKey;
        try
        {
            var user = await _nexusClient.ValidateKeyAsync(CancellationToken.None);
            IsNexusConnected = true;
            IsEditingNexusKey = false;
            IsNexusPremium = user.IsPremium;
            NexusUserName = user.Name;
            _settings.NexusApiKey = NexusApiKey;
            _settings.Save();

            ModsStatus = $"Подключено как {user.Name}{(user.IsPremium ? " (Premium)" : "")}.";
            await LoadTrendingModsAsync();
        }
        catch (NexusApiException ex)
        {
            IsNexusConnected = false;
            IsEditingNexusKey = true;
            ModsStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task LoadTrendingModsAsync() => await LoadModsAsync(_nexusClient.GetTrendingAsync);

    [RelayCommand]
    private async Task LoadLatestAddedModsAsync() => await LoadModsAsync(_nexusClient.GetLatestAddedAsync);

    [RelayCommand]
    private async Task LoadLatestUpdatedModsAsync() => await LoadModsAsync(_nexusClient.GetLatestUpdatedAsync);

    private async Task LoadModsAsync(Func<CancellationToken, Task<List<NexusMod>>> fetch)
    {
        if (!IsNexusConnected)
        {
            ModsStatus = "Сначала подключи Nexus API-ключ.";
            return;
        }

        IsLoadingMods = true;
        Mods.Clear();
        SelectedModFiles.Clear();
        SelectedMod = null;
        try
        {
            var mods = await fetch(CancellationToken.None);
            foreach (var mod in mods)
                Mods.Add(mod);
            ModsStatus = $"Нашёл {mods.Count} модов.";
        }
        catch (NexusApiException ex)
        {
            ModsStatus = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            ModsStatus = $"Ошибка сети: {ex.Message}";
        }
        finally
        {
            IsLoadingMods = false;
        }
    }

    partial void OnSelectedModChanged(NexusMod? value) => _ = LoadSelectedModFilesAsync(value);

    private async Task LoadSelectedModFilesAsync(NexusMod? mod)
    {
        SelectedModFiles.Clear();
        if (mod is null)
            return;

        try
        {
            var files = await _nexusClient.GetFilesAsync(mod.ModId, CancellationToken.None);
            foreach (var file in files)
                SelectedModFiles.Add(file);
        }
        catch (NexusApiException ex)
        {
            ModsStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenModPage(NexusMod mod) =>
        Process.Start(new ProcessStartInfo(NexusApiClient.BuildModPageUrl(mod.ModId)) { UseShellExecute = true });

    [RelayCommand]
    private async Task InstallModFileAsync(NexusFile file)
    {
        if (SelectedMod is null || string.IsNullOrWhiteSpace(GameRoot))
        {
            ModsStatus = "Сначала укажи папку игры в Настройках.";
            return;
        }

        if (!IsNexusPremium)
        {
            ModsStatus = "Без Premium скачивание только вручную — открываю страницу мода, нажми «Установить из файла» после скачивания.";
            OpenModPage(SelectedMod);
            return;
        }

        ModsStatus = $"Скачиваю {file.Name}...";
        var tempFile = Path.Combine(Path.GetTempPath(), $"nexus-mod-{Guid.NewGuid():N}-{file.FileName}");
        try
        {
            var downloadUrl = await _nexusClient.GetPremiumDownloadLinkAsync(SelectedMod.ModId, file.FileId, CancellationToken.None);
            await _dependencyInstaller.DownloadFileAsync(downloadUrl, tempFile, null, CancellationToken.None);
            _dependencyInstaller.InstallModArchive(tempFile, GameRoot);
            ModsStatus = $"Мод «{SelectedMod.Name}» установлен.";
        }
        catch (NexusApiException ex)
        {
            ModsStatus = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            ModsStatus = $"Не удалось установить: {ex.Message}";
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [RelayCommand]
    private void InstallModFromFile()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            ModsStatus = "Сначала укажи папку игры в Настройках.";
            return;
        }

        var dialog = new OpenFileDialog { Title = "Выбери скачанный архив мода", Filter = "Архивы (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar" };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            _dependencyInstaller.InstallModArchive(dialog.FileName, GameRoot);
            ModsStatus = "Мод установлен из файла.";
        }
        catch (IOException ex)
        {
            ModsStatus = $"Не удалось установить: {ex.Message}";
        }
    }
}

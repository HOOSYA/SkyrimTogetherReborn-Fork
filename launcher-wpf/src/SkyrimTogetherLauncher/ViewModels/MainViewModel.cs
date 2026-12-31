using System.Collections.ObjectModel;
using System.ComponentModel;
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
    public const string CurrentVersion = "0.3.0";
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

    // Serializes all mod installs (Nexus "Mod Manager Download" clicks arrive as independent,
    // unordered async calls - without this, two downloads finishing close together would extract
    // into Data\ at the same time and stomp each other's ModsStatus updates, with one install's
    // real failure silently masked by whichever task's status write happened last.
    private readonly SemaphoreSlim _installSemaphore = new(1, 1);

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
    private bool isAddressLibraryInstalled;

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

    [ObservableProperty]
    private string modLookupInput = "";

    public ObservableCollection<NexusMod> Mods { get; } = [];
    public ObservableCollection<NexusFile> SelectedModFiles { get; } = [];
    public ObservableCollection<InstalledModItem> InstalledMods { get; } = [];

    // Mirrors every setting in STServer.ini so the "Сервер" tab can edit it directly instead of
    // the user hand-editing the file. Section is a display-only group label; ini lookups only
    // ever use Key, so the actual [section] headers in the file don't need to match these.
    public ObservableCollection<ServerSettingItem> ServerSettings { get; } =
    [
        new() { Section = "ОБЩЕЕ", Key = "sLogLevel", Label = "Уровень логов (trace/debug/info/warn/error)" },
        new() { Section = "ОБЩЕЕ", Key = "bConsole", Label = "Консоль сервера", IsBool = true },

        new() { Section = "ПУБЛИЧНЫЙ СПИСОК", Key = "bAnnounceServer", Label = "Показывать в списке публичных серверов", IsBool = true },

        new() { Section = "ГЕЙМПЛЕЙ", Key = "fGoldLossFactor", Label = "Потеря золота при смерти (0 — ничего, 1 — всё)" },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "uTimeScale", Label = "Скорость игрового времени (0-1000)" },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "uDifficulty", Label = "Сложность (0 новичок — 5 легендарно)" },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnableMiscQuestSync", Label = "Синхронизация побочных квестов (экспериментально)", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnableItemDrops", Label = "Выпадение предметов при смерти (экспериментально)", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnableXpSync", Label = "Синхронизация опыта в бою", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bAutoPartyJoin", Label = "Автоматически вступать в группу", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bSyncPlayerCalendar", Label = "Синхронизировать календарь игроков", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnableDeathSystem", Label = "Кастомная система смерти", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bSyncPlayerHomes", Label = "Синхронизация сундуков/декора в домах", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnablePvp", Label = "PvP", IsBool = true },
        new() { Section = "ГЕЙМПЛЕЙ", Key = "bEnableGreetings", Label = "Приветствия NPC (может спамить репликами)", IsBool = true },

        new() { Section = "ПОЛИТИКА МОДОВ", Key = "bAllowMO2", Label = "Разрешить игроков с Mod Organizer 2", IsBool = true },
        new() { Section = "ПОЛИТИКА МОДОВ", Key = "bAllowSKSE", Label = "Разрешить игроков с SKSE", IsBool = true },
        new() { Section = "ПОЛИТИКА МОДОВ", Key = "bEnableModCheck", Label = "Отклонять несовпадающий список модов (loadorder.txt)", IsBool = true },

        new() { Section = "СЕРВЕР", Key = "sServerName", Label = "Название сервера" },
        new() { Section = "СЕРВЕР", Key = "sPassword", Label = "Пароль для входа (пусто — без пароля)" },
        new() { Section = "СЕРВЕР", Key = "sAdminPassword", Label = "Пароль администратора (пусто — отключено)" },
        new() { Section = "СЕРВЕР", Key = "uMaxPlayerCount", Label = "Максимум игроков" },
        new() { Section = "СЕРВЕР", Key = "uPort", Label = "Порт" },
        new() { Section = "СЕРВЕР", Key = "bPremiumMode", Label = "60 тиков/сек (вместо 30)", IsBool = true },
    ];

    // Grouped view of ServerSettings for the "Сервер" tab's editor, keyed by the same Section
    // label used above - computed once since the set of settings/groups never changes at runtime.
    public List<ServerSettingGroup> ServerSettingGroups { get; }

    public MainViewModel()
    {
        ServerSettingGroups = ServerSettings
            .GroupBy(s => s.Section)
            .Select(g => new ServerSettingGroup(g.Key, g.ToList()))
            .ToList();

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
            IsAddressLibraryInstalled = false;
            IsStrInstalled = false;
            return;
        }

        IsSkseInstalled = DependencyInstaller.IsSkseInstalled(GameRoot);
        IsAddressLibraryInstalled = DependencyInstaller.IsAddressLibraryInstalled(GameRoot);
        IsStrInstalled = DependencyInstaller.IsStrInstalled(GameRoot);
        _serverManager = new ServerManager(GameRoot);
        LoadServerSettings();
        RefreshInstalledMods();
    }

    [RelayCommand]
    private void RefreshInstalledMods()
    {
        foreach (var mod in InstalledMods)
            mod.PropertyChanged -= OnInstalledModPropertyChanged;
        InstalledMods.Clear();

        if (string.IsNullOrWhiteSpace(GameRoot) || !Directory.Exists(GameRoot))
            return;

        foreach (var mod in ModLibrary.ScanInstalledMods(GameRoot))
        {
            mod.PropertyChanged += OnInstalledModPropertyChanged;
            InstalledMods.Add(mod);
        }
    }

    private void OnInstalledModPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InstalledModItem.IsEnabled) || sender is not InstalledModItem { HasPlugin: true } mod)
            return;

        ModLibrary.SetPluginsEnabled([mod.PluginFileName!], mod.IsEnabled);
    }

    private void LoadServerSettings()
    {
        if (_serverManager is null)
            return;

        foreach (var item in ServerSettings)
        {
            var raw = _serverManager.ReadIniValue(item.Key);
            if (raw is null)
                continue;

            if (item.IsBool)
                item.BoolValue = bool.TryParse(raw, out var parsed) && parsed;
            else
                item.StringValue = raw;
        }
    }

    [RelayCommand]
    private void SaveServerSettings()
    {
        if (_serverManager is null)
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        foreach (var item in ServerSettings)
            _serverManager.WriteIniValue(item.Key, item.IsBool ? (item.BoolValue ? "true" : "false") : item.StringValue.Trim());

        StatusMessage = IsServerRunning
            ? "Настройки сервера сохранены. Перезапусти сервер, чтобы они вступили в силу."
            : "Настройки сервера сохранены.";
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
    private void OpenAddressLibraryDownloadPage()
    {
        DependencyInstaller.OpenAddressLibraryDownloadPage();
        StatusMessage = "Скачай архив Address Library со страницы в браузере, затем нажми «Установить из файла».";
    }

    [RelayCommand]
    private void InstallAddressLibraryFromFile()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        var dialog = new OpenFileDialog { Title = "Выбери скачанный архив Address Library", Filter = "Архивы (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar" };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            StatusMessage = _dependencyInstaller.InstallModArchive(dialog.FileName, GameRoot, trackInManifest: false)
                ? "Address Library установлена."
                : "Установка отменена.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusMessage = $"Не удалось установить Address Library: {ex.Message}";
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
            ModsStatus = "Без Premium — нажми зелёную кнопку «Mod Manager Download» (не «Manual») на странице мода, лаунчер подхватит скачивание сам.";
            OpenModPage(SelectedMod);
            return;
        }

        // Captured up front - SelectedMod can change while this await is queued behind another
        // install, and the message/manifest entry should still name the mod that was clicked.
        var modId = SelectedMod.ModId;
        var modName = SelectedMod.Name;
        var tempFile = Path.Combine(Path.GetTempPath(), $"nexus-mod-{Guid.NewGuid():N}-{file.FileName}");

        if (_installSemaphore.CurrentCount == 0)
            ModsStatus = $"«{modName}» встал в очередь — сейчас ставится другой мод...";
        await _installSemaphore.WaitAsync();
        try
        {
            ModsStatus = $"Скачиваю {file.Name}...";
            var downloadUrl = await _nexusClient.GetDownloadLinkAsync(modId, file.FileId, null, null, CancellationToken.None);
            await _dependencyInstaller.DownloadFileAsync(downloadUrl, tempFile, null, CancellationToken.None);
            ModsStatus = _dependencyInstaller.InstallModArchive(tempFile, GameRoot, modName)
                ? $"Мод «{modName}» установлен."
                : "Установка отменена.";
        }
        catch (NexusApiException ex)
        {
            ModsStatus = ex.Message;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ModsStatus = $"Не удалось установить «{modName}»: {ex.Message}";
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
            RefreshInstalledMods();
            _installSemaphore.Release();
        }
    }

    [RelayCommand]
    private async Task InstallModFromFileAsync()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            ModsStatus = "Сначала укажи папку игры в Настройках.";
            return;
        }

        var dialog = new OpenFileDialog { Title = "Выбери скачанный архив мода", Filter = "Архивы (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar" };
        if (dialog.ShowDialog() != true)
            return;

        if (_installSemaphore.CurrentCount == 0)
            ModsStatus = "Встал в очередь — сейчас ставится другой мод...";
        await _installSemaphore.WaitAsync();
        try
        {
            ModsStatus = _dependencyInstaller.InstallModArchive(dialog.FileName, GameRoot)
                ? "Мод установлен из файла."
                : "Установка отменена.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ModsStatus = $"Не удалось установить: {ex.Message}";
        }
        finally
        {
            RefreshInstalledMods();
            _installSemaphore.Release();
        }
    }

    /// <summary>
    /// The official API's trending/latest_added/latest_updated endpoints are fixed-length lists
    /// (no paging, no search) - this is the only way to reach an arbitrary mod through them.
    /// Accepts a bare numeric id or any nexusmods.com mod page URL.
    /// </summary>
    [RelayCommand]
    private async Task LookupModAsync()
    {
        if (!IsNexusConnected)
        {
            ModsStatus = "Сначала подключи Nexus API-ключ.";
            return;
        }

        var modId = ParseModId(ModLookupInput);
        if (modId is null)
        {
            ModsStatus = "Не распознал ссылку или ID мода.";
            return;
        }

        IsLoadingMods = true;
        try
        {
            var mod = await _nexusClient.GetModAsync(modId.Value, CancellationToken.None);
            var existing = Mods.FirstOrDefault(m => m.ModId == mod.ModId);
            if (existing is not null)
                Mods.Remove(existing);
            Mods.Insert(0, mod);
            SelectedMod = mod;
            ModsStatus = $"Найден мод «{mod.Name}».";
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

    private static int? ParseModId(string input)
    {
        input = input.Trim();
        if (input.Length == 0)
            return null;

        if (int.TryParse(input, out var plainId))
            return plainId;

        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            var match = System.Text.RegularExpressions.Regex.Match(uri.AbsolutePath, @"/mods/(\d+)");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var urlId))
                return urlId;
        }

        return null;
    }

    /// <summary>
    /// Entry point for an nxm:// link, forwarded here from either App's pipe server (we were
    /// already running when the Nexus "Mod Manager Download" button was clicked) or the pending
    /// link App captured from our own startup args (we were launched by that click).
    /// </summary>
    public void HandleNxmLink(string nxmUrl) => _ = HandleNxmLinkAsync(nxmUrl);

    private async Task HandleNxmLinkAsync(string nxmUrl)
    {
        if (!Uri.TryCreate(nxmUrl, UriKind.Absolute, out var uri) || !uri.Scheme.Equals("nxm", StringComparison.OrdinalIgnoreCase))
            return;

        // nxm://<game-domain>/mods/<modId>/files/<fileId>?key=...&expires=...
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 3 || !int.TryParse(segments[1], out var modId) || !long.TryParse(segments[^1], out var fileId))
        {
            ModsStatus = "Не удалось разобрать ссылку nxm.";
            return;
        }

        var queryParams = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.OrdinalIgnoreCase);

        queryParams.TryGetValue("key", out var key);
        long? expires = queryParams.TryGetValue("expires", out var expiresStr) && long.TryParse(expiresStr, out var parsedExpires)
            ? parsedExpires
            : null;

        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры в Настройках — потом повтори скачивание мода на сайте Nexus.";
            SelectedTab = 2;
            return;
        }

        SelectedTab = 3;
        var tempFile = Path.Combine(Path.GetTempPath(), $"nexus-mod-{Guid.NewGuid():N}.archive");

        if (_installSemaphore.CurrentCount == 0)
            ModsStatus = $"Мод (id {modId}) встал в очередь — сейчас ставится другой...";
        await _installSemaphore.WaitAsync();
        try
        {
            ModsStatus = $"Скачиваю мод по ссылке с Nexus (id {modId})...";
            string modName;
            try
            {
                modName = (await _nexusClient.GetModAsync(modId, CancellationToken.None)).Name ?? $"Nexus mod #{modId}";
            }
            catch (NexusApiException)
            {
                modName = $"Nexus mod #{modId}";
            }

            var downloadUrl = await _nexusClient.GetDownloadLinkAsync(modId, fileId, key, expires, CancellationToken.None);
            await _dependencyInstaller.DownloadFileAsync(downloadUrl, tempFile, null, CancellationToken.None);
            ModsStatus = _dependencyInstaller.InstallModArchive(tempFile, GameRoot, modName)
                ? $"Мод «{modName}» установлен."
                : "Установка отменена.";
        }
        catch (NexusApiException ex)
        {
            ModsStatus = ex.Message;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ModsStatus = $"Не удалось установить мод (id {modId}): {ex.Message}";
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
            RefreshInstalledMods();
            _installSemaphore.Release();
        }
    }
}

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
    public const string CurrentVersion = "0.4.0";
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
    private string modsStatus = "Введи свой API-ключ Nexus (бесплатный, из настроек аккаунта), чтобы скачивать моды кнопкой «Mod Manager Download» на вкладке NEXUS.";

    public ObservableCollection<InstalledModItem> InstalledMods { get; } = [];
    public ObservableCollection<DiagnosticFileItem> CrashDumps { get; } = [];
    public ObservableCollection<DiagnosticFileItem> LauncherLogs { get; } = [];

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
        RefreshDiagnostics();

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
    private void RefreshDiagnostics()
    {
        CrashDumps.Clear();
        foreach (var dump in DiagnosticsService.GetCrashDumps(GameRoot))
            CrashDumps.Add(dump);

        LauncherLogs.Clear();
        foreach (var log in DiagnosticsService.GetLauncherLogFiles())
            LauncherLogs.Add(log);
    }

    [RelayCommand]
    private void OpenCrashDumpsFolder()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        DiagnosticsService.OpenFolder(GameRoot);
    }

    [RelayCommand]
    private void OpenLauncherLogsFolder() => DiagnosticsService.OpenFolder(DiagnosticsService.LauncherLogDirectory);

    [RelayCommand]
    private void CopyDiagnosticPath(DiagnosticFileItem item)
    {
        System.Windows.Clipboard.SetText(item.FullPath);
        StatusMessage = $"Путь скопирован: {item.FullPath}";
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
    private void OpenRaceMenuDownloadPage()
    {
        DependencyInstaller.OpenRaceMenuDownloadPage();
        StatusMessage = "Скачай архив RaceMenu со страницы в браузере, затем нажми «Установить из файла».";
    }

    /// <summary>
    /// Optional - only the RaceMenu-look-sharing co-op feature needs it, unlike SKSE/Address
    /// Library which the game won't even start without. Mirrors InstallAddressLibraryFromFile
    /// exactly (trackInManifest: false - it's a dependency, not a mod the user should toggle).
    /// </summary>
    [RelayCommand]
    private void InstallRaceMenuFromFile()
    {
        if (string.IsNullOrWhiteSpace(GameRoot))
        {
            StatusMessage = "Сначала укажи папку игры.";
            return;
        }

        var dialog = new OpenFileDialog { Title = "Выбери скачанный архив RaceMenu", Filter = "Архивы (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar" };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            StatusMessage = _dependencyInstaller.InstallModArchive(dialog.FileName, GameRoot, trackInManifest: false)
                ? "RaceMenu установлен."
                : "Установка отменена.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusMessage = $"Не удалось установить RaceMenu: {ex.Message}";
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

            ModsStatus = $"Подключено как {user.Name}{(user.IsPremium ? " (Premium)" : "")}. Теперь кнопка «Mod Manager Download» на вкладке NEXUS скачивает мод прямо в лаунчер.";
        }
        catch (NexusApiException ex)
        {
            IsNexusConnected = false;
            IsEditingNexusKey = true;
            ModsStatus = ex.Message;
        }
    }

    /// <summary>
    /// Mirrors a mod-install message into the persistent bottom status bar too (StatusMessage),
    /// not just the Mods tab's own ModsStatus line - so a download/install triggered from the
    /// NEXUS tab still shows its progress bar and result after switching tabs.
    /// </summary>
    private void SetModsStatus(string message)
    {
        ModsStatus = message;
        StatusMessage = message;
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

        IsInstalling = true;
        InstallProgress = 0;
        if (_installSemaphore.CurrentCount == 0)
            SetModsStatus("Встал в очередь — сейчас ставится другой мод...");
        await _installSemaphore.WaitAsync();
        try
        {
            // No download phase for a local file - jump straight to "done downloading" so the
            // progress bar doesn't just sit at 0% while extraction (which has no fine-grained
            // progress of its own) runs.
            InstallProgress = 1;
            SetModsStatus("Устанавливаю...");
            SetModsStatus(_dependencyInstaller.InstallModArchive(dialog.FileName, GameRoot)
                ? "Мод установлен из файла."
                : "Установка отменена.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetModsStatus($"Не удалось установить: {ex.Message}");
        }
        finally
        {
            RefreshInstalledMods();
            _installSemaphore.Release();
            IsInstalling = false;
        }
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

        IsInstalling = true;
        InstallProgress = 0;
        if (_installSemaphore.CurrentCount == 0)
            SetModsStatus($"Мод (id {modId}) встал в очередь — сейчас ставится другой...");
        await _installSemaphore.WaitAsync();
        try
        {
            SetModsStatus($"Скачиваю мод по ссылке с Nexus (id {modId})...");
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
            var progress = new Progress<double>(p => InstallProgress = p);
            await _dependencyInstaller.DownloadFileAsync(downloadUrl, tempFile, progress, CancellationToken.None);

            // Extraction below has no fine-grained progress of its own - the download is the
            // slow part, so once it's done just show the bar as full rather than leaving it at
            // whatever percentage the last reported chunk happened to land on.
            InstallProgress = 1;
            SetModsStatus($"Устанавливаю «{modName}»...");
            SetModsStatus(_dependencyInstaller.InstallModArchive(tempFile, GameRoot, modName)
                ? $"Мод «{modName}» установлен."
                : "Установка отменена.");
        }
        catch (NexusApiException ex)
        {
            SetModsStatus(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetModsStatus($"Не удалось установить мод (id {modId}): {ex.Message}");
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
            RefreshInstalledMods();
            _installSemaphore.Release();
            IsInstalling = false;
        }
    }
}

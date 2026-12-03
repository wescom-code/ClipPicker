using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using ClipPicker.BackgroundHost.Localization;
using ClipPicker.BackgroundHost.Services;
using ClipPicker.BackgroundHost.Settings;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private bool _isPrimaryInstance;
    private AppSettings _settings = new();
    private LiveClipboardWatcher? _liveWatcher;
    private ClipboardCoordinator? _coordinator;
    private NotifyIcon? _trayIcon;
    private Icon? _loadedTrayIcon;
    private string? _stableIconResource;
    private ToolStripMenuItem? _statusMenuItem;
    private ToolStripMenuItem? _openFolderItem;
    private ToolStripMenuItem? _layoutMenuItem;
    private ToolStripMenuItem? _layoutFlatItem;
    private ToolStripMenuItem? _layoutCategorizedItem;
    private ToolStripMenuItem? _layoutPicturesItem;
    private ToolStripMenuItem? _pauseMenuItem;
    private ToolStripMenuItem? _refreshItem;
    private ToolStripMenuItem? _clearItem;
    private ToolStripMenuItem? _pinMenuItem;
    private ToolStripMenuItem? _startupMenuItem;
    private ToolStripMenuItem? _settingsItem;
    private ToolStripMenuItem? _exitItem;
    private SettingsWindow? _settingsWindow;
    private DashboardSnapshot _lastSnapshot = DashboardSnapshot.Empty;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Global\ClipPicker_BackgroundHost_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _isPrimaryInstance = true;
        _settings = SettingsStore.Load();
        AppStrings.SetLanguage(_settings.Language);
        (_loadedTrayIcon, _stableIconResource) = InitializeIconResources();

        ApplyNavPaneRegistration();
        StartupRegistrar.SetEnabled(_settings.RunAtStartup);

        _liveWatcher = new LiveClipboardWatcher(Math.Max(50, _settings.MaxProjectedItems));
        _coordinator = new ClipboardCoordinator(_settings, _liveWatcher, _stableIconResource);
        _coordinator.SyncCompleted += OnSyncCompleted;

        InitializeTrayIcon();
        _coordinator.Start();
    }

    private static (Icon TrayIcon, string? IconResourcePath) InitializeIconResources()
    {
        string sourceIco = Path.Combine(AppContext.BaseDirectory, "Assets", "clippicker.ico");
        string appDataDir = ProjectionOptions.GetDefaultAppDataDir();
        string stableIco = Path.Combine(appDataDir, "clippicker.ico");

        try
        {
            if (File.Exists(sourceIco))
            {
                Directory.CreateDirectory(appDataDir);
                File.Copy(sourceIco, stableIco, overwrite: true);
                var icon = new Icon(stableIco);
                return (icon, $"{stableIco},0");
            }
        }
        catch
        {
            // Fall back to packaged resource or process icon below.
        }

        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/clippicker.ico"));
            if (streamInfo is not null)
            {
                Directory.CreateDirectory(appDataDir);
                using (var fs = File.Create(stableIco))
                {
                    streamInfo.Stream.CopyTo(fs);
                }

                return (new Icon(stableIco), $"{stableIco},0");
            }
        }
        catch
        {
            // Ignore and fall back.
        }

        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath) &&
            !Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            Icon? extracted = Icon.ExtractAssociatedIcon(processPath);
            if (extracted is not null)
            {
                return (extracted, $"{processPath},0");
            }
        }

        return (SystemIcons.Application, null);
    }

    private void InitializeTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) => RefreshTrayMenuStatus();

        _statusMenuItem = new ToolStripMenuItem(AppStrings.TrayStarting) { Enabled = false };
        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(new ToolStripSeparator());

        _openFolderItem = new ToolStripMenuItem();
        _openFolderItem.Click += (_, _) => OpenRootFolder();
        menu.Items.Add(_openFolderItem);

        _layoutMenuItem = new ToolStripMenuItem();
        _layoutFlatItem = new ToolStripMenuItem();
        _layoutFlatItem.Click += (_, _) => SetLayoutMode(ProjectionLayoutMode.Flat);

        _layoutCategorizedItem = new ToolStripMenuItem();
        _layoutCategorizedItem.Click += (_, _) => SetLayoutMode(ProjectionLayoutMode.CategorizedFolders);

        _layoutPicturesItem = new ToolStripMenuItem();
        _layoutPicturesItem.Click += (_, _) => SetLayoutMode(ProjectionLayoutMode.FlatPicturesTemplate);

        _layoutMenuItem.DropDownItems.AddRange([_layoutFlatItem, _layoutCategorizedItem, _layoutPicturesItem]);
        menu.Items.Add(_layoutMenuItem);

        _pauseMenuItem = new ToolStripMenuItem();
        _pauseMenuItem.Click += (_, _) => TogglePause();
        menu.Items.Add(_pauseMenuItem);

        _refreshItem = new ToolStripMenuItem();
        _refreshItem.Click += (_, _) => _coordinator?.SyncNow();
        menu.Items.Add(_refreshItem);

        _clearItem = new ToolStripMenuItem();
        _clearItem.Click += (_, _) => _coordinator?.ClearCache();
        menu.Items.Add(_clearItem);

        _pinMenuItem = new ToolStripMenuItem();
        _pinMenuItem.Click += (_, _) => ToggleNavPanePin();
        menu.Items.Add(_pinMenuItem);

        _startupMenuItem = new ToolStripMenuItem();
        _startupMenuItem.Click += (_, _) => ToggleStartup();
        menu.Items.Add(_startupMenuItem);

        menu.Items.Add(new ToolStripSeparator());

        _settingsItem = new ToolStripMenuItem();
        _settingsItem.Click += (_, _) => ShowSettingsWindow();
        menu.Items.Add(_settingsItem);

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(_exitItem);

        _trayIcon = new NotifyIcon
        {
            Text = "ClipPicker",
            Icon = _loadedTrayIcon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowSettingsWindow();

        UpdateLocalizedTrayTexts();
        UpdateMenuCheckStates();
    }

    private void UpdateLocalizedTrayTexts()
    {
        if (_openFolderItem is not null) _openFolderItem.Text = AppStrings.TrayOpenFolder;
        if (_layoutMenuItem is not null) _layoutMenuItem.Text = AppStrings.TrayLayoutMenu;
        if (_layoutFlatItem is not null) _layoutFlatItem.Text = AppStrings.TrayLayoutFlat;
        if (_layoutCategorizedItem is not null) _layoutCategorizedItem.Text = AppStrings.TrayLayoutCategorized;
        if (_layoutPicturesItem is not null) _layoutPicturesItem.Text = AppStrings.TrayLayoutPictures;
        if (_pauseMenuItem is not null) _pauseMenuItem.Text = AppStrings.TrayPause;
        if (_refreshItem is not null) _refreshItem.Text = AppStrings.TraySyncNow;
        if (_clearItem is not null) _clearItem.Text = AppStrings.TrayClearCache;
        if (_pinMenuItem is not null) _pinMenuItem.Text = AppStrings.TrayPinNavPane;
        if (_startupMenuItem is not null) _startupMenuItem.Text = AppStrings.TrayRunAtStartup;
        if (_settingsItem is not null) _settingsItem.Text = AppStrings.TraySettings;
        if (_exitItem is not null) _exitItem.Text = AppStrings.TrayExit;

        if (_statusMenuItem is not null)
        {
            _statusMenuItem.Text = AppStrings.TrayStatusFormat(_lastSnapshot);
        }

        if (_trayIcon is not null)
        {
            _trayIcon.Text = AppStrings.TrayTooltip(_lastSnapshot);
        }
    }

    private void RefreshTrayMenuStatus()
    {
        if (_coordinator is not null)
        {
            _lastSnapshot = _coordinator.RefreshDiskStatsIfNeeded();
        }

        if (_statusMenuItem is not null)
        {
            _statusMenuItem.Text = AppStrings.TrayStatusFormat(_lastSnapshot);
        }
    }

    private void OnSyncCompleted(DashboardSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_settingsWindow is { IsVisible: true } && _coordinator is not null)
            {
                snapshot = _coordinator.RefreshDiskStatsIfNeeded();
            }

            _lastSnapshot = snapshot;

            if (_statusMenuItem is not null)
            {
                _statusMenuItem.Text = AppStrings.TrayStatusFormat(snapshot);
            }

            if (_trayIcon is not null)
            {
                _trayIcon.Text = AppStrings.TrayTooltip(snapshot);
            }

            _settingsWindow?.UpdateDashboard(snapshot);
        });
    }

    private void SetLayoutMode(ProjectionLayoutMode mode)
    {
        _settings.LayoutMode = mode;
        ApplyAndSaveSettings(_settings);
    }

    private void TogglePause()
    {
        _settings.IsPaused = !_settings.IsPaused;
        ApplyAndSaveSettings(_settings);
    }

    private void ToggleNavPanePin()
    {
        _settings.PinToNavPane = !_settings.PinToNavPane;
        ApplyAndSaveSettings(_settings);
    }

    private void ToggleStartup()
    {
        _settings.RunAtStartup = !_settings.RunAtStartup;
        ApplyAndSaveSettings(_settings);
    }

    private void ApplyAndSaveSettings(AppSettings updated)
    {
        _settings = updated;
        AppStrings.SetLanguage(_settings.Language);
        SettingsStore.Save(_settings);
        ApplyNavPaneRegistration();
        StartupRegistrar.SetEnabled(_settings.RunAtStartup);
        _coordinator?.UpdateSettings(_settings);
        UpdateLocalizedTrayTexts();
        UpdateMenuCheckStates();
    }

    private void ApplyNavPaneRegistration()
    {
        string root = ProjectionOptions.GetDefaultRootPath();
        if (_settings.PinToNavPane)
        {
            string displayName = AppStrings.ResolveNavPaneName(_settings.NavPaneDisplayName);
            ShellNavRegistrar.Register(root, displayName, _stableIconResource);
        }
        else
        {
            ShellNavRegistrar.Unregister();
        }
    }

    private void UpdateMenuCheckStates()
    {
        if (_pauseMenuItem is not null) _pauseMenuItem.Checked = _settings.IsPaused;
        if (_pinMenuItem is not null) _pinMenuItem.Checked = _settings.PinToNavPane;
        if (_startupMenuItem is not null) _startupMenuItem.Checked = _settings.RunAtStartup;
        if (_layoutFlatItem is not null) _layoutFlatItem.Checked = _settings.LayoutMode == ProjectionLayoutMode.Flat;
        if (_layoutCategorizedItem is not null) _layoutCategorizedItem.Checked = _settings.LayoutMode == ProjectionLayoutMode.CategorizedFolders;
        if (_layoutPicturesItem is not null) _layoutPicturesItem.Checked = _settings.LayoutMode == ProjectionLayoutMode.FlatPicturesTemplate;
    }

    private void ShowSettingsWindow()
    {
        if (_settingsWindow is not null && _settingsWindow.IsVisible)
        {
            if (_coordinator is not null)
            {
                _lastSnapshot = _coordinator.RefreshDiskStatsIfNeeded();
                _settingsWindow.UpdateDashboard(_lastSnapshot);
            }

            _settingsWindow.Activate();
            return;
        }

        _lastSnapshot = _coordinator?.RefreshDiskStatsIfNeeded() ?? _lastSnapshot;
        _settingsWindow = new SettingsWindow(
            _settings,
            _coordinator?.ActiveDittoDbPath,
            _lastSnapshot,
            _coordinator?.IgnoredStore ?? new IgnoredItemStore(),
            ApplyAndSaveSettings,
            () => _coordinator?.ClearCache(),
            key => _coordinator?.RestoreIgnoredItem(key),
            () => _coordinator?.ClearIgnoredItems());
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private static void OpenRootFolder()
    {
        string root = ProjectionOptions.GetDefaultRootPath();
        Directory.CreateDirectory(root);
        Process.Start(new ProcessStartInfo("explorer.exe", root) { UseShellExecute = true });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_isPrimaryInstance && _settings.UnpinOnExit)
        {
            try
            {
                ShellNavRegistrar.Unregister();
            }
            catch
            {
                // Best-effort cleanup on exit.
            }
        }

        _trayIcon?.Dispose();
        _loadedTrayIcon?.Dispose();
        _coordinator?.Dispose();
        _liveWatcher?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

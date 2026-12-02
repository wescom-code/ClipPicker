using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ClipPicker.BackgroundHost.Localization;
using ClipPicker.BackgroundHost.Services;
using ClipPicker.BackgroundHost.Settings;
using ClipPicker.Core.Models;
using ClipPicker.Core.Providers;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost;

public partial class SettingsWindow : Window
{
    private static readonly string[] PresetTemplates =
    [
        FileNameTemplates.Default,
        FileNameTemplates.WithDate,
        FileNameTemplates.Minimal,
        FileNameTemplates.DateFirstNoIndex
    ];

    private readonly AppSettings _settings;
    private readonly string? _activeDittoPath;
    private readonly IgnoredItemStore _ignoredStore;
    private readonly Action<AppSettings> _onApply;
    private readonly Action _onClearCache;
    private readonly Action<string> _onRestoreIgnored;
    private readonly Action _onClearIgnored;
    private DashboardSnapshot _snapshot;
    private bool _isInitializing = true;
    private bool _saved;

    public SettingsWindow(
        AppSettings settings,
        string? activeDittoPath,
        DashboardSnapshot snapshot,
        IgnoredItemStore ignoredStore,
        Action<AppSettings> onApply,
        Action onClearCache,
        Action<string> onRestoreIgnored,
        Action onClearIgnored)
    {
        InitializeComponent();
        _settings = settings;
        _activeDittoPath = activeDittoPath;
        _snapshot = snapshot;
        _ignoredStore = ignoredStore;
        _onApply = onApply;
        _onClearCache = onClearCache;
        _onRestoreIgnored = onRestoreIgnored;
        _onClearIgnored = onClearIgnored;

        LoadValues();
        ApplyLocalization();
        _isInitializing = false;
        UpdateTemplatePreview();
    }

    public void UpdateDashboard(DashboardSnapshot snapshot)
    {
        _snapshot = snapshot;
        RenderDashboard();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_saved)
        {
            // Revert temporary language preview if user cancelled.
            AppStrings.SetLanguage(_settings.Language);
        }

        base.OnClosed(e);
    }

    private void LoadValues()
    {
        LanguageCombo.SelectedIndex = (int)_settings.Language;
        NavPaneNameBox.Text = _settings.NavPaneDisplayName ?? string.Empty;

        LayoutFlatRadio.IsChecked = _settings.LayoutMode == ProjectionLayoutMode.Flat;
        LayoutCategorizedRadio.IsChecked = _settings.LayoutMode == ProjectionLayoutMode.CategorizedFolders;
        LayoutPicturesRadio.IsChecked = _settings.LayoutMode == ProjectionLayoutMode.FlatPicturesTemplate;

        string currentTemplate = string.IsNullOrWhiteSpace(_settings.FileNameTemplate)
            ? FileNameTemplates.Default
            : _settings.FileNameTemplate;
        FileNameTemplateBox.Text = currentTemplate;

        int presetIndex = Array.FindIndex(PresetTemplates, t => string.Equals(t, currentTemplate, StringComparison.OrdinalIgnoreCase));
        TemplatePresetCombo.SelectedIndex = presetIndex >= 0 ? presetIndex : PresetTemplates.Length;

        FileModeCombo.SelectedIndex = (int)_settings.FileMode;
        IncludeFilesCheck.IsChecked = _settings.IncludeFiles;
        IncludeFoldersCheck.IsChecked = _settings.IncludeFolders;
        IncludeImagesCheck.IsChecked = _settings.IncludeImages;
        IncludeTextCheck.IsChecked = _settings.IncludeText;
        MaxItemsBox.Text = _settings.MaxProjectedItems.ToString();

        UseDittoCheck.IsChecked = _settings.UseDittoHistory;
        CustomDittoPathBox.Text = _settings.CustomDittoDbPath ?? string.Empty;

        PinNavPaneCheck.IsChecked = _settings.PinToNavPane;
        UnpinOnExitCheck.IsChecked = _settings.UnpinOnExit;
        IgnoreOnDeleteCheck.IsChecked = _settings.IgnoreOnManualDelete;
        RunAtStartupCheck.IsChecked = _settings.RunAtStartup;
        PausedCheck.IsChecked = _settings.IsPaused;
        ExcludedProcessesBox.Text = string.Join(", ", _settings.ExcludedProcesses);
    }

    private void ApplyLocalization()
    {
        Title = AppStrings.SettingsTitle;
        HeaderText.Text = AppStrings.SettingsHeader;

        LanguageNavGroup.Header = AppStrings.GroupLanguageNav;
        LanguageLabel.Text = AppStrings.LabelLanguage;
        LangAutoItem.Content = AppStrings.LangAuto;
        LangZhTwItem.Content = AppStrings.LangZhTw;
        LangEnUsItem.Content = AppStrings.LangEnUs;
        NavPaneNameLabel.Text = AppStrings.LabelNavPaneName;
        NavPaneNameHint.Text = AppStrings.HintNavPaneName;

        LayoutGroup.Header = AppStrings.GroupLayout;
        LayoutFlatRadio.Content = AppStrings.RadioLayoutFlat;
        LayoutCategorizedRadio.Content = AppStrings.RadioLayoutCategorized;
        LayoutPicturesRadio.Content = AppStrings.RadioLayoutPictures;

        FileNameGroup.Header = AppStrings.GroupFileNameFormat;
        PresetDefaultItem.Content = AppStrings.PresetDefault;
        PresetWithDateItem.Content = AppStrings.PresetWithDate;
        PresetMinimalItem.Content = AppStrings.PresetMinimal;
        PresetDateFirstItem.Content = AppStrings.PresetDateFirst;
        PresetCustomItem.Content = AppStrings.PresetCustom;
        TemplateTokensHint.Text = AppStrings.HintTemplateTokens;
        TemplateSortHintText.Text = AppStrings.HintTemplateSort;

        FileModeGroup.Header = AppStrings.GroupFileMode;
        FileModeSmartItem.Content = AppStrings.FileModeSmart;
        FileModeShortcutItem.Content = AppStrings.FileModeShortcut;
        FileModeCopyItem.Content = AppStrings.FileModeCopy;

        ContentGroup.Header = AppStrings.GroupContent;
        IncludeFilesCheck.Content = AppStrings.CheckIncludeFiles;
        IncludeFoldersCheck.Content = AppStrings.CheckIncludeFolders;
        IncludeImagesCheck.Content = AppStrings.CheckIncludeImages;
        IncludeTextCheck.Content = AppStrings.CheckIncludeText;
        MaxItemsLabel.Text = AppStrings.LabelMaxItems;

        DittoGroup.Header = AppStrings.GroupDitto;
        UseDittoCheck.Content = AppStrings.CheckUseDitto;
        string? detected = _activeDittoPath ?? DittoPathResolver.Resolve(_settings.CustomDittoDbPath);
        DittoStatusText.Text = string.IsNullOrEmpty(detected)
            ? AppStrings.DittoNotFound
            : AppStrings.DittoActive(detected);
        BrowseDittoBtn.Content = AppStrings.BtnBrowse;

        IntegrationGroup.Header = AppStrings.GroupIntegration;
        PinNavPaneCheck.Content = AppStrings.CheckPinNavPane;
        UnpinOnExitCheck.Content = AppStrings.CheckUnpinOnExit;
        IgnoreOnDeleteCheck.Content = AppStrings.CheckIgnoreOnDelete;
        RunAtStartupCheck.Content = AppStrings.CheckRunAtStartup;
        PausedCheck.Content = AppStrings.CheckPaused;
        RefreshIgnoredButtonText();
        ExcludedProcessesLabel.Text = AppStrings.LabelExcludedProcesses;

        ClearCacheBtn.Content = AppStrings.BtnClearCache;
        OpenFolderBtn.Content = AppStrings.BtnOpenFolder;
        CancelBtn.Content = AppStrings.BtnCancel;
        SaveBtn.Content = AppStrings.BtnSave;

        RenderDashboard();
        UpdateTemplatePreview();
    }

    private void RenderDashboard()
    {
        ProjectionStats stats = _snapshot.Stats;
        DashDiskTitleText.Text = AppStrings.DashDiskTitle;
        DashDiskValueText.Text = ProjectionStatsCalculator.FormatBytes(stats.RealDiskBytes);
        DashDiskSubText.Text = AppStrings.DashDiskSub(stats);

        DashItemsTitleText.Text = AppStrings.DashItemsTitle;
        DashItemsValueText.Text = AppStrings.DashItemsValue(stats.TotalItems);
        DashItemsSubText.Text = AppStrings.DashItemsSub(stats);

        DashCacheTitleText.Text = AppStrings.DashCacheTitle;
        DashCacheValueText.Text = AppStrings.DashCacheValue(_snapshot.CachedPngCount);
        DashCacheSubText.Text = AppStrings.DashCacheSub(_snapshot.PngCacheHits);

        DashSourceTitleText.Text = AppStrings.DashSourceTitle;
        DashSourceValueText.Text = AppStrings.DashSourceValue(_snapshot);
        DashSourceSubText.Text = AppStrings.DashSourceSub(_ignoredStore.Count);
    }

    private void RefreshIgnoredButtonText() =>
        ManageIgnoredBtn.Content = AppStrings.BtnManageIgnored(_ignoredStore.Count);

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        AppLanguage selected = LanguageCombo.SelectedIndex switch
        {
            1 => AppLanguage.ZhTw,
            2 => AppLanguage.EnUs,
            _ => AppLanguage.Auto
        };
        AppStrings.SetLanguage(selected);
        ApplyLocalization();
    }

    private void TemplatePresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        int idx = TemplatePresetCombo.SelectedIndex;
        if (idx >= 0 && idx < PresetTemplates.Length)
        {
            FileNameTemplateBox.Text = PresetTemplates[idx];
        }
    }

    private void FileNameTemplateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        string text = FileNameTemplateBox.Text.Trim();
        int presetIndex = Array.FindIndex(PresetTemplates, t => string.Equals(t, text, StringComparison.OrdinalIgnoreCase));
        int desiredComboIdx = presetIndex >= 0 ? presetIndex : PresetTemplates.Length;
        if (TemplatePresetCombo.SelectedIndex != desiredComboIdx)
        {
            _isInitializing = true;
            TemplatePresetCombo.SelectedIndex = desiredComboIdx;
            _isInitializing = false;
        }

        UpdateTemplatePreview();
    }

    private void UpdateTemplatePreview()
    {
        string template = FileNameTemplateBox.Text;
        var sampleLatest = new VirtualClipboardItem(
            "sample-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard,
            DateTimeOffset.Now, AppStrings.SampleReportName, @"C:\Temp\Report.pdf");
        var sampleOld = new VirtualClipboardItem(
            "sample-2", ClipboardItemKind.Image, ClipboardSource.Ditto,
            DateTimeOffset.Now.AddMinutes(-5), AppStrings.SampleShotName, BinaryPayload: [1, 2]);

        ProjectionLabels labels = AppStrings.GetProjectionLabels();
        string preview0 = ProjectionEngine.FormatProjectedFileName(sampleLatest, 0, 2, template, appendLnkExtension: false, labels: labels);
        string preview1 = ProjectionEngine.FormatProjectedFileName(sampleOld, 1, 2, template, appendLnkExtension: false, labels: labels);
        TemplatePreviewText.Text = AppStrings.PreviewFormat(preview0, preview1);

        bool startsWithIndex = Regex.IsMatch(template, @"^\s*\{index(?::\d+)?\}", RegexOptions.IgnoreCase);
        TemplateSortHintText.Visibility = startsWithIndex ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ManageIgnored_Click(object sender, RoutedEventArgs e)
    {
        var win = new IgnoredItemsWindow(_ignoredStore, _onRestoreIgnored, _onClearIgnored)
        {
            Owner = this
        };
        win.ShowDialog();
        RefreshIgnoredButtonText();
        RenderDashboard();
    }

    private void BrowseDitto_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = AppStrings.BrowseDittoTitle,
            Filter = AppStrings.BrowseDittoFilter,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            CustomDittoPathBox.Text = dialog.FileName;
        }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        _onClearCache();
        System.Windows.MessageBox.Show(this, AppStrings.MsgCacheCleared, "ClipPicker", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenRootFolder_Click(object sender, RoutedEventArgs e)
    {
        string root = ProjectionOptions.GetDefaultRootPath();
        Directory.CreateDirectory(root);
        Process.Start(new ProcessStartInfo("explorer.exe", root) { UseShellExecute = true });
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _settings.Language = LanguageCombo.SelectedIndex switch
        {
            1 => AppLanguage.ZhTw,
            2 => AppLanguage.EnUs,
            _ => AppLanguage.Auto
        };
        _settings.NavPaneDisplayName = string.IsNullOrWhiteSpace(NavPaneNameBox.Text)
            ? null
            : NavPaneNameBox.Text.Trim();

        _settings.LayoutMode = LayoutCategorizedRadio.IsChecked == true
            ? ProjectionLayoutMode.CategorizedFolders
            : LayoutPicturesRadio.IsChecked == true
                ? ProjectionLayoutMode.FlatPicturesTemplate
                : ProjectionLayoutMode.Flat;

        _settings.FileNameTemplate = string.IsNullOrWhiteSpace(FileNameTemplateBox.Text)
            ? FileNameTemplates.Default
            : FileNameTemplateBox.Text.Trim();

        _settings.FileMode = FileModeCombo.SelectedIndex switch
        {
            1 => FileProjectionMode.ShortcutOnly,
            2 => FileProjectionMode.CopySmallFiles,
            _ => FileProjectionMode.SmartHardlinkOrShortcut
        };

        _settings.IncludeFiles = IncludeFilesCheck.IsChecked == true;
        _settings.IncludeFolders = IncludeFoldersCheck.IsChecked == true;
        _settings.IncludeImages = IncludeImagesCheck.IsChecked == true;
        _settings.IncludeText = IncludeTextCheck.IsChecked == true;

        if (int.TryParse(MaxItemsBox.Text.Trim(), out int maxItems))
        {
            _settings.MaxProjectedItems = Math.Clamp(maxItems, 5, 200);
        }

        _settings.UseDittoHistory = UseDittoCheck.IsChecked == true;
        _settings.CustomDittoDbPath = string.IsNullOrWhiteSpace(CustomDittoPathBox.Text)
            ? null
            : CustomDittoPathBox.Text.Trim();

        _settings.PinToNavPane = PinNavPaneCheck.IsChecked == true;
        _settings.UnpinOnExit = UnpinOnExitCheck.IsChecked == true;
        _settings.IgnoreOnManualDelete = IgnoreOnDeleteCheck.IsChecked == true;
        _settings.RunAtStartup = RunAtStartupCheck.IsChecked == true;
        _settings.IsPaused = PausedCheck.IsChecked == true;
        _settings.ExcludedProcesses = ExcludedProcessesBox.Text
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _saved = true;
        _onApply(_settings);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}

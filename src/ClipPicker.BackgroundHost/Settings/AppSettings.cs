using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipPicker.BackgroundHost.Localization;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost.Settings;

public sealed class AppSettings
{
    public AppLanguage Language { get; set; } = AppLanguage.Auto;
    public string? NavPaneDisplayName { get; set; }
    public ProjectionLayoutMode LayoutMode { get; set; } = ProjectionLayoutMode.Flat;
    public FileProjectionMode FileMode { get; set; } = FileProjectionMode.SmartHardlinkOrShortcut;
    public string FileNameTemplate { get; set; } = FileNameTemplates.Default;
    public int MaxProjectedItems { get; set; } = 40;
    public bool IncludeFiles { get; set; } = true;
    public bool IncludeFolders { get; set; } = true;
    public bool IncludeImages { get; set; } = true;
    public bool IncludeText { get; set; } = false;
    public bool UseDittoHistory { get; set; } = true;
    public string? CustomDittoDbPath { get; set; }
    public bool PinToNavPane { get; set; } = true;
    public bool UnpinOnExit { get; set; } = true;
    public bool IgnoreOnManualDelete { get; set; } = true;
    public bool RunAtStartup { get; set; } = false;
    public bool IsPaused { get; set; } = false;
    public List<string> ExcludedProcesses { get; set; } =
    [
        "KeePass",
        "KeePassXC",
        "1Password",
        "Bitwarden"
    ];

    public ProjectionOptions ToProjectionOptions(string? iconResourcePath = null) => new()
    {
        RootPath = ProjectionOptions.GetDefaultRootPath(),
        LayoutMode = LayoutMode,
        FileMode = FileMode,
        FileNameTemplate = string.IsNullOrWhiteSpace(FileNameTemplate)
            ? FileNameTemplates.Default
            : FileNameTemplate,
        MaxProjectedItems = Math.Clamp(MaxProjectedItems, 5, 200),
        IconResourcePath = iconResourcePath,
        Labels = AppStrings.GetProjectionLabels()
    };
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsFilePath =>
        Path.Combine(ProjectionOptions.GetDefaultAppDataDir(), "settings.json");

    public static AppSettings Load()
    {
        string path = SettingsFilePath;
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        string path = SettingsFilePath;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(settings, JsonOptions));
    }
}

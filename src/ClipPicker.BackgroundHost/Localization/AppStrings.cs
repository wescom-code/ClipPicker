using System.Globalization;
using ClipPicker.BackgroundHost.Services;
using ClipPicker.Core.Models;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost.Localization;

public enum AppLanguage
{
    Auto = 0,
    ZhTw = 1,
    EnUs = 2
}

public static class AppStrings
{
    private static AppLanguage _configuredLanguage = AppLanguage.Auto;

    public static void SetLanguage(AppLanguage language) => _configuredLanguage = language;

    public static bool IsEnglish => ResolveEffectiveLanguage() == AppLanguage.EnUs;

    public static AppLanguage ResolveEffectiveLanguage()
    {
        if (_configuredLanguage != AppLanguage.Auto)
        {
            return _configuredLanguage;
        }

        string iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(iso, "zh", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.ZhTw
            : AppLanguage.EnUs;
    }

    public static ProjectionLabels GetProjectionLabels() =>
        IsEnglish ? ProjectionLabels.English : ProjectionLabels.TraditionalChinese;

    public static string DefaultNavPaneName =>
        IsEnglish ? "ClipPicker (Clipboard)" : "ClipPicker (剪貼簿)";

    public static string ResolveNavPaneName(string? customName) =>
        string.IsNullOrWhiteSpace(customName) ? DefaultNavPaneName : customName.Trim();

    public static string ScreenshotPrefix => IsEnglish ? "Screenshot" : "截圖";
    public static string TextPrefix => IsEnglish ? "Text" : "文字";

    // Tray menu
    public static string TrayStarting => IsEnglish ? "ClipPicker Starting..." : "ClipPicker 啟動中...";
    public static string TrayStatusFormat(DashboardSnapshot snapshot)
    {
        string size = ProjectionStatsCalculator.FormatBytes(snapshot.Stats.RealDiskBytes);
        int count = snapshot.Stats.TotalItems;
        bool hasDitto = !string.IsNullOrEmpty(snapshot.DittoPath);

        if (IsEnglish)
        {
            string state = snapshot.IsPaused ? "Paused" : "Running";
            string ditto = hasDitto ? " · Ditto" : string.Empty;
            string unit = count == 1 ? "item" : "items";
            return $"ClipPicker {state} · {count} {unit} ({size}{ditto})";
        }
        else
        {
            string state = snapshot.IsPaused ? "已暫停" : "運行中";
            string ditto = hasDitto ? " · Ditto" : string.Empty;
            return $"ClipPicker {state} · {count} 筆 (實際 {size}{ditto})";
        }
    }

    public static string TrayTooltip(DashboardSnapshot snapshot)
    {
        int count = snapshot.Stats.TotalItems;
        string raw = IsEnglish
            ? (snapshot.IsPaused
                ? $"ClipPicker (Paused · {count} {(count == 1 ? "item" : "items")})"
                : $"ClipPicker ({count} {(count == 1 ? "item" : "items")})")
            : (snapshot.IsPaused
                ? $"ClipPicker (已暫停 · {count} 筆)"
                : $"ClipPicker ({count} 筆)");
        return raw.Length <= 63 ? raw : raw[..63];
    }

    // Dashboard cards
    public static string DashDiskTitle => IsEnglish ? "Real Disk Used" : "實際額外佔用";
    public static string DashDiskSub(ProjectionStats stats) => IsEnglish
        ? $"Apparent {ProjectionStatsCalculator.FormatBytes(stats.ApparentBytes)} · Saved {ProjectionStatsCalculator.FormatBytes(stats.HardlinkSavedBytes)}"
        : $"邏輯 {ProjectionStatsCalculator.FormatBytes(stats.ApparentBytes)} · 省 {ProjectionStatsCalculator.FormatBytes(stats.HardlinkSavedBytes)}";

    public static string DashItemsTitle => IsEnglish ? "Projected Items" : "已投影項目";
    public static string DashItemsValue(int total) => IsEnglish ? $"{total}" : $"{total} 筆";
    public static string DashItemsSub(ProjectionStats stats)
    {
        var parts = new List<string>();
        if (IsEnglish)
        {
            parts.Add($"F {stats.FileCount}");
            parts.Add($"Dir {stats.FolderCount}");
            parts.Add($"Img {stats.ImageCount}");
            if (stats.TextCount > 0) parts.Add($"Txt {stats.TextCount}");
        }
        else
        {
            parts.Add($"檔 {stats.FileCount}");
            parts.Add($"夾 {stats.FolderCount}");
            parts.Add($"圖 {stats.ImageCount}");
            if (stats.TextCount > 0) parts.Add($"文 {stats.TextCount}");
        }

        return string.Join(" · ", parts);
    }

    public static string DashCacheTitle => IsEnglish ? "DIB→PNG Cache" : "圖片轉檔快取";
    public static string DashCacheValue(int cached) => IsEnglish ? $"{cached} cached" : $"{cached} 張";
    public static string DashCacheSub(int hits) => IsEnglish ? $"{hits} cache hits" : $"快取命中 {hits} 次";

    public static string DashSourceTitle => IsEnglish ? "Source & Status" : "來源與狀態";
    public static string DashSourceValue(DashboardSnapshot snapshot)
    {
        if (snapshot.IsPaused)
        {
            return IsEnglish ? "Paused" : "已暫停";
        }

        bool hasDitto = !string.IsNullOrEmpty(snapshot.DittoPath);
        return hasDitto
            ? (IsEnglish ? "Ditto Connected" : "Ditto 已連線")
            : (IsEnglish ? "Live Only" : "僅即時剪貼簿");
    }

    public static string DashSourceSub(int ignoredCount) =>
        IsEnglish ? $"{ignoredCount} hidden items" : $"已隱藏 {ignoredCount} 筆";

    public static string TrayOpenFolder => IsEnglish ? "Open ClipPicker Folder" : "開啟 ClipPicker 資料夾";
    public static string TrayLayoutMenu => IsEnglish ? "Layout Mode" : "切換佈局模式";
    public static string TrayLayoutFlat => IsEnglish ? "Mode A: Flat Single List (Default)" : "方案 A：扁平單層展開（預設）";
    public static string TrayLayoutCategorized => IsEnglish ? "Mode B: Latest at Root + Subfolders" : "方案 B：最新置頂＋分類子資料夾";
    public static string TrayLayoutPictures => IsEnglish ? "Mode C: Flat + Pictures Template" : "方案 C：扁平＋圖片檢視模板";
    public static string TrayPause => IsEnglish ? "Pause Clipboard Monitoring" : "暫停監聽剪貼簿";
    public static string TraySyncNow => IsEnglish ? "Sync Now" : "立即重新同步";
    public static string TrayClearCache => IsEnglish ? "Clear Cache & Projected Files" : "清空快取與投影";
    public static string TrayPinNavPane => IsEnglish ? "Pin to Navigation Pane" : "釘選於左側導航欄";
    public static string TrayRunAtStartup => IsEnglish ? "Run at Windows Startup" : "開機自動啟動";
    public static string TraySettings => IsEnglish ? "Settings..." : "設定...";
    public static string TrayExit => IsEnglish ? "Exit ClipPicker" : "結束 ClipPicker";

    // Settings Window
    public static string SettingsTitle => IsEnglish ? "ClipPicker Settings" : "ClipPicker 設定";
    public static string SettingsHeader => IsEnglish ? "ClipPicker Clipboard File Picker Settings" : "ClipPicker 剪貼簿檔案選擇器設定";
    public static string GroupLanguageNav => IsEnglish ? "Language & Navigation Pane" : "介面語言與導航欄顯示";
    public static string LabelLanguage => IsEnglish ? "Language:" : "介面語言：";
    public static string LangAuto => IsEnglish ? "Follow Windows Display Language (Auto)" : "跟隨 Windows 系統語言（自動）";
    public static string LangZhTw => "繁體中文";
    public static string LangEnUs => "English";
    public static string LabelNavPaneName => IsEnglish ? "Navigation Pane Display Name (blank = default):" : "左側導航欄顯示名稱（留空使用預設）：";
    public static string HintNavPaneName => IsEnglish
        ? "Default: ClipPicker (Clipboard) — short names avoid truncation in narrow file dialog sidebars."
        : "預設：ClipPicker (剪貼簿) — 簡短名稱可避免在較窄的「選擇檔案」左側欄被截斷，亦可自訂如「ClipPicker - 從剪貼簿選取文件」。";

    public static string GroupLayout => IsEnglish ? "Navigation Pane Layout Mode" : "導航欄顯示佈局模式";
    public static string RadioLayoutFlat => IsEnglish
        ? "Mode A: Flat Single List (Default) — Show all recent items immediately"
        : "方案 A：扁平單層展開（預設）— 點開立即列出全部最近項目";
    public static string RadioLayoutCategorized => IsEnglish
        ? "Mode B: Latest Batch at Root + Category Subfolders (Files / Folders / Images / Text)"
        : "方案 B：最新置頂＋分類子資料夾（檔案 / 資料夾 / 截圖 / 文字）";
    public static string RadioLayoutPictures => IsEnglish
        ? "Mode C: Flat + Pictures View Template (Favors thumbnails & manual Group By)"
        : "方案 C：扁平單層＋圖片檢視模板（利於縮圖與手動右鍵分群）";

    public static string GroupFileNameFormat => IsEnglish ? "Item File Name Format" : "項目檔名格式";
    public static string PresetDefault => IsEnglish
        ? "Default: Index + Time + Type ({index}_{time}_[{type}]_{name})"
        : "預設：序號＋時間＋類型 ({index}_{time}_[{type}]_{name})";
    public static string PresetWithDate => IsEnglish
        ? "Full Date & Time ({index}_{datetime}_[{type}]_{name})"
        : "完整日期時間 ({index}_{datetime}_[{type}]_{name})";
    public static string PresetMinimal => IsEnglish
        ? "Minimal ({index}_{name})"
        : "極簡風格 ({index}_{name})";
    public static string PresetDateFirst => IsEnglish
        ? "Date First, No Index ({datetime}_{type}_{name})"
        : "日期優先無序號 ({datetime}_{type}_{name})";
    public static string PresetCustom => IsEnglish ? "Custom Format..." : "自訂格式...";
    public static string HintTemplateTokens => IsEnglish
        ? "Tokens: {index} auto / {index:3} custom digits, {type} type, {latest} current batch, {date} yyMMdd, {time} HHmmss, {datetime} yyMMdd-HHmmss, {name} original name"
        : "可用變數：{index} 自動序號 / {index:3} 自訂位數, {type} 類型, {latest} 僅最新[目前], {date} yyMMdd, {time} HHmmss, {datetime} yyMMdd-HHmmss, {name} 原檔名";
    public static string HintTemplateSort => IsEnglish
        ? "Tip: Without leading {index}, Windows File Dialogs sort A→Z ascending by default (oldest first). Switch dialog sort to Date modified (descending) if desired."
        : "提示：未以 {index} 開頭時，選擇檔案對話框預設按名稱遞增排序會讓較舊項目排在上方，建議於對話框改選「依修改日期遞減」排序。";
    public static string PreviewFormat(string p0, string p1) =>
        IsEnglish ? $"Preview: {p0}  |  {p1}" : $"預覽：{p0}  ｜  {p1}";
    public static string SampleReportName => IsEnglish ? "Report.pdf" : "報告.pdf";
    public static string SampleShotName => IsEnglish ? "Screenshot.png" : "截圖.png";

    public static string GroupFileMode => IsEnglish ? "Copied File (CF_HDROP) Projection Mode" : "複製檔案 (CF_HDROP) 投影方式";
    public static string FileModeSmart => IsEnglish
        ? "Smart (Hardlink on same drive to keep extension; .lnk across drives)"
        : "智慧模式（同磁碟建 Hardlink 保留副檔名，跨碟建 .lnk）";
    public static string FileModeShortcut => IsEnglish
        ? "Shortcut Only (Always create .lnk shortcut)"
        : "純捷徑模式（永遠建立 .lnk 捷徑）";
    public static string FileModeCopy => IsEnglish
        ? "Copy Small Files (Copy <= 10 MB, .lnk for larger files)"
        : "小檔複製模式（10MB 內實體複製，其餘建 .lnk）";

    public static string GroupContent => IsEnglish ? "Projected Content & Limit" : "投影內容與上限";
    public static string CheckIncludeFiles => IsEnglish ? "Include copied files (CF_HDROP)" : "包含複製的檔案 (CF_HDROP)";
    public static string CheckIncludeFolders => IsEnglish ? "Include copied folders (.lnk shortcut for Folder Picker dialogs)" : "包含複製的資料夾 (建立 .lnk 捷徑，供「選擇資料夾」使用)";
    public static string CheckIncludeImages => IsEnglish ? "Include screenshots & images (auto-converted to PNG)" : "包含截圖與圖片 (自動轉存 PNG)";
    public static string CheckIncludeText => IsEnglish ? "Project copied plain text as .txt files" : "將複製的純文字投影為 .txt 檔";
    public static string LabelMaxItems => IsEnglish ? "Max retained items:" : "最大保留項目數：";

    public static string GroupDitto => IsEnglish ? "Ditto Clipboard History Integration" : "Ditto 歷史資料庫整合";
    public static string CheckUseDitto => IsEnglish ? "Automatically read Ditto history (Ditto.db)" : "自動讀取 Ditto 歷史複製項目 (Ditto.db)";
    public static string DittoNotFound => IsEnglish
        ? "Status: Ditto.db not found (using live clipboard monitoring only)"
        : "目前狀態：未偵測到 Ditto.db（僅使用即時剪貼簿監聽）";
    public static string DittoActive(string path) =>
        IsEnglish ? $"Active DB: {path}" : $"目前使用：{path}";
    public static string BtnBrowse => IsEnglish ? "Browse..." : "瀏覽...";
    public static string BrowseDittoTitle => IsEnglish ? "Select Ditto Database (Ditto.db)" : "選擇 Ditto 資料庫 (Ditto.db)";
    public static string BrowseDittoFilter => IsEnglish
        ? "Ditto SQLite Database (*.db)|*.db|All files (*.*)|*.*"
        : "Ditto SQLite 資料庫 (*.db)|*.db|所有檔案 (*.*)|*.*";

    public static string GroupIntegration => IsEnglish ? "System Integration & Privacy" : "系統整合與隱私";
    public static string CheckPinNavPane => IsEnglish ? "Pin to File Explorer & File Dialog navigation pane" : "釘選到檔案總管與「選擇檔案」左側導航欄";
    public static string CheckUnpinOnExit => IsEnglish ? "Auto-hide from navigation pane when ClipPicker exits" : "結束 ClipPicker 時自動從左側導航欄隱藏";
    public static string CheckIgnoreOnDelete => IsEnglish
        ? "Deleting an item inside ClipPicker folder hides it permanently (keeps Ditto intact)"
        : "在 ClipPicker 資料夾內按 Delete 刪除項目時，永久隱藏該項目（不刪 Ditto）";
    public static string CheckRunAtStartup => IsEnglish ? "Launch ClipPicker automatically at Windows sign-in" : "Windows 登入時自動啟動 ClipPicker";
    public static string CheckPaused => IsEnglish ? "Pause clipboard monitoring" : "暫停監聽剪貼簿";
    public static string BtnManageIgnored(int count) =>
        IsEnglish ? $"Manage Hidden Items ({count})..." : $"管理已隱藏項目 ({count})...";
    public static string LabelExcludedProcesses => IsEnglish
        ? "Excluded process names (comma-separated, skip capture when focused):"
        : "排除程式名稱（逗號分隔，前景視窗符合時不擷取）：";

    public static string BtnClearCache => IsEnglish ? "Clear Cache" : "清空快取";
    public static string MsgCacheCleared => IsEnglish ? "Cleared current cache and projected items." : "已清除目前快取與投影項目。";
    public static string BtnOpenFolder => IsEnglish ? "Open Folder" : "開啟投影資料夾";
    public static string BtnCancel => IsEnglish ? "Cancel" : "取消";
    public static string BtnSave => IsEnglish ? "Save & Apply" : "儲存並套用";

    // Ignored Items Window
    public static string IgnoredTitle => IsEnglish ? "Manage Hidden Items" : "管理已隱藏項目";
    public static string IgnoredDesc => IsEnglish
        ? "These items are hidden from ClipPicker (they remain untouched in Ditto). Select items below to restore:"
        : "以下項目已在 ClipPicker 中隱藏（不會從 Ditto 刪除）。你可以選取後恢復顯示：";
    public static string ColType => IsEnglish ? "Type" : "類型";
    public static string ColName => IsEnglish ? "Name" : "名稱";
    public static string ColHiddenAt => IsEnglish ? "Hidden At" : "隱藏時間";
    public static string BtnRestoreAll => IsEnglish ? "Restore All" : "全部恢復";
    public static string BtnRestoreSelected => IsEnglish ? "Restore Selected" : "恢復選取項目";
    public static string BtnClose => IsEnglish ? "Close" : "關閉";

    public static string KindDisplay(ClipboardItemKind kind) => kind switch
    {
        ClipboardItemKind.File => IsEnglish ? "File" : "檔案",
        ClipboardItemKind.Folder => IsEnglish ? "Folder" : "資料夾",
        ClipboardItemKind.Image => IsEnglish ? "Image" : "截圖",
        _ => IsEnglish ? "Text" : "文字"
    };
}

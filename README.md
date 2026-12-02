# ClipPicker

[繁體中文](README_zh.md) | **English**

**ClipPicker** is a lightweight Windows background utility that pins your **current clipboard** and **clipboard history** directly into the **File Explorer & File Open/Save Dialog (`IFileOpenDialog`) navigation pane** (alongside OneDrive / iCloud).

Instead of pasting screenshots into Paint or hunting down the folder of a file you just copied before uploading it to a browser, Discord, or email client, simply click **ClipPicker** in the left sidebar of any standard file or folder picker dialog and select the item immediately.

---

## Features

* **Navigation Pane Integration**: Appears in the left sidebar of Windows File Explorer and standard Open/Save/Folder Picker dialogs via per-user `HKCU` Shell Namespace registration (no admin privileges or MSIX signing required).
* **Multi-Source Clipboard Capture**:
  * **Live Clipboard**: Instantly captures copied files, folders, screenshots/bitmaps, and optional plain text via `AddClipboardFormatListener`.
  * **Ditto Clipboard Manager (`Ditto.db`)**: Automatically discovers standard, Microsoft Store, and portable Ditto installations and reads historical clips in strict `ReadOnly` SQLite WAL mode with a bounded 200-entry `CF_DIB → PNG` LRU cache.
* **Smart File & Folder Projection**:
  * **Files (`CF_HDROP`)**: Uses zero-extra-space NTFS **hardlinks** on the same volume (preserving real extensions for file dialog extension filters) and falls back to **`.lnk` shortcuts** across volumes or cloud reparse points; also supports Shortcut-only or Small-file Copy modes.
  * **Folders**: Projects copied directories as `.lnk` shortcuts (enabled by default) so modern Folder Picker dialogs resolve directly to the original folder path.
  * **Images (`PNG` / `CF_DIB` / `CF_DIBV5`)**: Losslessly encoded as `.png` using Windows Imaging Component (WIC) for universal web upload compatibility and native thumbnails.
  * **Multi-File Batch Preservation**: Copies of multiple files in a single `Ctrl+C` share a `BatchId`; the newest batch is never split or truncated even if it exceeds `MaxProjectedItems`.
  * **Self-Copy Loop Protection**: Automatically ignores paths inside `%LOCALAPPDATA%\ClipPicker\Root` so copying items from ClipPicker itself never creates recursive duplicates.
* **Three Switchable Layout Modes**:
  * **Mode A (Default — Flat)**: Single-level folder sorted newest-first (`FolderType=Generic`).
  * **Mode B (Categorized Subfolders)**: Latest batch pinned at root; older entries organized into `Copied Files`, `Copied Folders`, `Screenshots & Images`, and `Clipboard Text`.
  * **Mode C (Flat + Pictures Template)**: Flat layout with `FolderType=Pictures` to favor larger thumbnails and manual Explorer grouping.
* **Customizable File Name Templates**:
  * Tokens: `{index}`, `{index:N}` (custom 1–8 digit zero padding), `{type}`, `{latest}`, `{date}` (`yyMMdd`), `{time}` (`HHmmss`), `{datetime}` (`yyMMdd-HHmmss`), `{name}`.
  * Default: `{index}_{time}_[{type}]_{name}`.
* **Hide Items Without Touching Ditto**: Pressing `Delete` on a projected item inside `ClipPicker\Root` records its key in `%LOCALAPPDATA%\ClipPicker\ignored.json` without modifying `Ditto.db`. Hidden items can be reviewed or restored anytime in Settings.
* **Bilingual UI & Privacy Controls**: Supports **English** and **Traditional Chinese** (with Windows display language auto-detection), custom navigation pane display name, process exclusion list (defaults: `KeePass`, `KeePassXC`, `1Password`, `Bitwarden`), pause toggle, auto-hide on exit, and run at Windows sign-in.

---

## Requirements

* Windows 10 (1809+) or Windows 11
* [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (or .NET 8+ SDK to build from source)
* *(Optional)* [Ditto Clipboard Manager](https://ditto-cp.sourceforge.io/) for persistent history across restarts and pre-launch clips

---

## Getting Started

### Build & Run from Source

```powershell
# Clone the repository and restore/build
dotnet build ClipPicker.slnx

# Run the unit test suites
dotnet test tests/ClipPicker.Core.Tests/ClipPicker.Core.Tests.csproj
dotnet test tests/ClipPicker.Shell.Tests/ClipPicker.Shell.Tests.csproj

# Launch the system tray host
dotnet run --project src/ClipPicker.BackgroundHost/ClipPicker.BackgroundHost.csproj
```

Once running:
1. A **ClipPicker** icon appears in the Windows system tray (double-click to open Settings, or right-click for quick actions).
2. Open any browser or desktop app's **Open / Upload File** dialog and click **ClipPicker (Clipboard)** in the left navigation pane.

### Manual Navigation Pane Helper Scripts

If you ever want to test or clean up the `HKCU` Shell Namespace registry keys independently of the tray app:

```powershell
# Register left navigation pane entry -> %LOCALAPPDATA%\ClipPicker\Root
.\scripts\Register-NavPane.ps1

# Remove left navigation pane entry
.\scripts\Unregister-NavPane.ps1
```

---

## Project Structure

```text
ClipPicker/
├── ClipPicker.slnx
├── docs/
│   └── ARCHITECTURE.md                  # Architecture & design notes
├── scripts/
│   ├── Register-NavPane.ps1             # Dev helper to register HKCU nav pane item
│   └── Unregister-NavPane.ps1           # Dev helper to remove HKCU nav pane item
├── src/
│   ├── ClipPicker.Core/                 # Models, CF_HDROP / CF_DIB parsers, Ditto.db reader
│   ├── ClipPicker.Shell/                # ProjectionEngine, IgnoredItemStore, Shell registrar
│   └── ClipPicker.BackgroundHost/       # WPF/Tray host, LiveClipboardWatcher, localization, UI
└── tests/
    ├── ClipPicker.Core.Tests/           # Parser & DittoDbProvider unit tests
    └── ClipPicker.Shell.Tests/          # ProjectionEngine & IgnoredItemStore unit tests
```

## Runtime Data Paths

All user configuration and projected cache files live under `%LOCALAPPDATA%\ClipPicker\`:
* `settings.json` — User preferences
* `ignored.json` — Permanently hidden items list
* `manifest.json` — Incremental projection state index (stored outside `Root`)
* `clippicker.ico` — Deployed icon asset for Explorer / Shell
* `Root\` — Projected shortcuts, hardlinks, and PNG files exposed in File Dialogs

## Why Not Windows `Win + V` Clipboard History?

Windows `Win + V` (`Clipboard.GetHistoryItemsAsync()`) has two OS-level restrictions that make it unsuitable as a background file-picker source:
1. It **does not store copied files (`CF_HDROP`)** from File Explorer—only text, HTML, and images.
2. `GetHistoryItemsAsync()` requires both Package Identity (MSIX/Sparse Package) and an **active foreground window**, returning `AccessDenied` when queried from a background tray host.

ClipPicker solves this by combining live `AddClipboardFormatListener` capture with read-only `Ditto.db` integration. See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the full technical analysis.

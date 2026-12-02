# ClipPicker

**正體中文** | [English](README.md)

**ClipPicker** 是一個輕量的 Windows 常駐工具，能將你**當下複製的內容**與**剪貼簿歷史紀錄**直接掛載到 **檔案總管與「選擇檔案 / 儲存檔案 (`IFileOpenDialog`)」對話框的左側導航欄**（與 OneDrive、iCloud 同層級）。

在瀏覽器上傳圖片、透過 LINE / Discord 傳送剛剛複製的檔案或截圖時，不再需要先開小畫家另存新檔或一層層翻找資料夾；只要在選檔視窗左側點擊 **ClipPicker**，即可直接選取使用。

---

## 主要功能

* **左側導航欄原生整合**：透過 `HKCU` Shell Namespace 註冊，直接出現在檔案總管與各應用程式的「選擇檔案／選擇資料夾」對話框左側欄（無需系統管理員權限或 MSIX 憑證簽章）。
* **雙來源剪貼簿擷取**：
  * **即時剪貼簿監聽**：透過 Win32 `AddClipboardFormatListener` 即時捕獲 `Ctrl+C` 的檔案、資料夾、螢幕截圖／圖片與可選純文字。
  * **Ditto 資料庫整合 (`Ditto.db`)**：自動偵測標準安裝版、Microsoft Store 版與免安裝 Portable 版 Ditto 資料庫，以嚴格唯讀 (`Mode=ReadOnly`) 模式讀取 WAL 資料庫歷史紀錄，並內建 200 筆有界 `CF_DIB → PNG` LRU 快取，避免每次刷新重複轉檔。
* **智慧檔案與資料夾投影**：
  * **複製的檔案 (`CF_HDROP`)**：預設採智慧模式——與投影目錄同磁碟時建立 **NTFS 硬連結 (Hardlink)**（不佔額外資料空間且保留原副檔名，可正常通過選檔副檔名篩選），跨磁碟或雲端佔位檔則自動改建 **`.lnk` 捷徑**；亦可於設定切換純 `.lnk` 或小檔複製模式。
  * **複製的資料夾**：預設開啟支援，自動建立 `.lnk` 資料夾捷徑，在現代「選擇資料夾」對話框中點選後會直接解析回傳原始資料夾路徑。
  * **截圖與圖片 (`PNG` / `CF_DIB` / `CF_DIBV5`)**：透過 Windows 內建 WIC (`BmpBitmapDecoder` / `PngBitmapEncoder`) 無損轉存為 `.png`，確保網頁上傳相容性與原生縮圖預覽。
  * **同批次多檔完整保留**：單次 `Ctrl+C` 多個檔案共享 `BatchId`；最新一批複製就算超過 `MaxProjectedItems` 上限也會完整顯示不截斷。
  * **防自我複製套娃**：自動過濾位於 `%LOCALAPPDATA%\ClipPicker\Root` 底下的路徑，避免在 ClipPicker 內按複製時產生遞迴重複項目。
* **三種可切換佈局模式**：
  * **方案 A（預設 — 扁平單層展開）**：所有項目依時間由新到舊直接展開於根目錄 (`FolderType=Generic`)，零多餘點擊。
  * **方案 B（最新置頂＋分類子資料夾）**：最新批次置頂於根目錄，其餘依類型歸入 `歷史複製檔案`、`歷史資料夾`、`歷史截圖與圖片`、`剪貼簿文字`。
  * **方案 C（扁平單層＋圖片檢視模板）**：維持扁平結構並套用 `FolderType=Pictures`，便於縮圖瀏覽與手動開啟「群組依據」。
* **可自訂檔名格式範本**：
  * 支援變數：`{index}`、`{index:N}`（自訂 1–8 位補零長度）、`{type}`、`{latest}`、`{date}` (`yyMMdd`)、`{time}` (`HHmmss`)、`{datetime}` (`yyMMdd-HHmmss`)、`{name}`。
  * 預設格式：`{index}_{time}_[{type}]_{name}`。
* **不刪 Ditto 即可永久隱藏項目**：直接在 `ClipPicker\Root` 內對不想再看到的項目按 `Delete`，系統會將其識別鍵記錄到 `%LOCALAPPDATA%\ClipPicker\ignored.json` 並自動隱藏，完全不動到 `Ditto.db`；隨時可於設定視窗開啟「管理已隱藏項目」恢復顯示。
* **雙語介面與隱私控制**：支援**正體中文**與 **English**（可跟隨 Windows 系統語言自動切換）、可自訂左側導航欄顯示名稱、前景排除名單（預設排除 `KeePass`、`KeePassXC`、`1Password`、`Bitwarden`）、暫停監聽、結束程式自動從左側隱藏 (`UnpinOnExit`) 與開機自動啟動。

---

## 系統需求

* Windows 10 (1809+) 或 Windows 11
* [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（若要從原始碼建置需安裝 .NET 8+ SDK）
* *（選配）*[Ditto Clipboard Manager](https://ditto-cp.sourceforge.io/)：用於提供跨重啟及啟動前的長期歷史紀錄

---

## 快速開始

### 從原始碼建置與啟動

```powershell
# 建置整個解決方案
dotnet build ClipPicker.slnx

# 執行單元測試
dotnet test tests/ClipPicker.Core.Tests/ClipPicker.Core.Tests.csproj
dotnet test tests/ClipPicker.Shell.Tests/ClipPicker.Shell.Tests.csproj

# 啟動系統匣背景常駐程式
dotnet run --project src/ClipPicker.BackgroundHost/ClipPicker.BackgroundHost.csproj
```

啟動後：
1. 右下角系統匣會出現 **ClipPicker** 圖示（雙擊開啟設定視窗，右鍵可快速切換模式、暫停、同步或清空快取）。
2. 在瀏覽器或任意軟體開啟「選擇檔案 / 選擇資料夾」對話框，點擊左側導航欄的 **ClipPicker (剪貼簿)** 即可直接選取項目。

### 手動註冊／移除左側導航欄輔助腳本

若需單獨測試或手動清除 `HKCU` Shell Namespace 登錄檔機碼：

```powershell
# 手動註冊左側導航欄項目 -> %LOCALAPPDATA%\ClipPicker\Root
.\scripts\Register-NavPane.ps1

# 手動解除左側導航欄項目
.\scripts\Unregister-NavPane.ps1
```

---

## 專案結構

```text
ClipPicker/
├── ClipPicker.slnx
├── docs/
│   └── ARCHITECTURE.md                  # 完整系統架構與設計文件
├── scripts/
│   ├── Register-NavPane.ps1             # 開發用：註冊左側導航欄腳本
│   └── Unregister-NavPane.ps1           # 開發用：移除左側導航欄腳本
├── src/
│   ├── ClipPicker.Core/                 # 資料模型、CF_HDROP / CF_DIB 解析器、Ditto.db 讀取器
│   ├── ClipPicker.Shell/                # ProjectionEngine 投影引擎、IgnoredItemStore、Shell 註冊
│   └── ClipPicker.BackgroundHost/       # WPF 系統匣宿主、即時剪貼簿監聽、多語系與設定 UI
└── tests/
    ├── ClipPicker.Core.Tests/           # 解析器與 DittoDbProvider 單元測試
    └── ClipPicker.Shell.Tests/          # 投影引擎與隱藏清單單元測試
```

## 本機資料存放位置

所有設定與投影快取皆存放於 `%LOCALAPPDATA%\ClipPicker\`：
* `settings.json` — 使用者設定檔
* `ignored.json` — 永久隱藏項目清單
* `manifest.json` — 投影目錄增量同步索引（獨立存放於 `Root` 之外）
* `clippicker.ico` — 提供給檔案總管與 Shell 顯示的圖示檔
* `Root\` — 投影給「選擇檔案」對話框讀取的捷徑、硬連結與 PNG 快取目錄

## 為什麼不直接使用 Windows 內建的 `Win + V` 剪貼簿歷史？

Windows `Win + V`（`Clipboard.GetHistoryItemsAsync()`）在作業系統層級有兩項限制，無法滿足本工具需求：
1. **不儲存檔案 (`CF_HDROP`)**：在檔案總管複製檔案不會進入 `Win + V` 歷史紀錄。
2. **嚴格禁止背景讀取**：`GetHistoryItemsAsync()` 要求程式必須擁有 Package Identity 且呼叫當下為**前景焦點視窗**，常駐背景程式呼叫會直接回傳 `AccessDenied`。

因此 ClipPicker 改採「即時 `AddClipboardFormatListener` 監聽 ＋ 唯讀整合 `Ditto.db`」的架構。詳細技術調研請參閱 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

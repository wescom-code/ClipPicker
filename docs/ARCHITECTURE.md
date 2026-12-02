# ClipPicker 系統架構與開發規劃文件

> **目標**：建立一個 Windows 常駐擴充工具，讓使用者在任意應用程式開啟「選擇檔案 (`IFileOpenDialog` / `GetOpenFileName`)」對話框時，可以直接從左側導航欄（類似 OneDrive / iCloud 的位置）點擊進入 **ClipPicker**，直接選取**目前剪貼簿**或**歷史複製紀錄（包含檔案、截圖與可選文字）**。

---

## 1. 核心技術調研總結

### 1.1 左側導航欄掛載與 Cloud Filter API 評估

在 Windows 檔案總管與標準「選擇檔案」對話框左側導航欄出現獨立節點，**並非** `CfRegisterSyncRoot` 自動賦予的功能，而是兩個不同層級的機制：

1. **導航欄顯示（Shell Namespace 掛載）**
   * **Unpackaged Win32 方案（推薦用於 V1）**：透過 `HKCU` Registry 建立自訂 CLSID，搭配 Windows 內建的 Shell File System Folder Handler (`{0E5AAE11-A475-4c5b-AB00-C66DE400274E}`)，設定 `TargetFolderPath` 與 `System.IsPinnedToNameSpaceTree = 1`，並註冊於 `Explorer\Desktop\NameSpace`。
   * **Packaged (MSIX / Sparse Package) 方案**：搭配 `StorageProviderSyncRootManager.Register` 與 App Manifest 宣告，由系統管理 Cloud Provider 節點（V2 若導入完整 CFAPI 並需要原生狀態欄/圖示整合時可採用）。

2. **Cloud Filter API (`cfapi`) 是否合適？**
   * **不適合單純用來做 V1**：
     * 對於**已存在本機的檔案 (`CF_HDROP`)**，若使用 CFAPI 佔位符並在讀取時水合 (`CF_CALLBACK_TYPE_FETCH_DATA`)，反而會把原檔位元組再複製一份進 Sync Root，造成磁碟重複寫入與大型檔案延遲。改用 `.lnk` 捷徑（或同磁碟區 Hardlink）效能與空間利用率遠高於 CFAPI。
     * 對於**縮圖預覽**：Dehydrated 佔位符在對話框切換成縮圖檢視時，Windows 預設不會為佔位符產生縮圖（常見錯誤 `WTS_E_NOSTORAGEPROVIDERTHUMBNAILHANDLER`），需額外實作並註冊 COM `IThumbnailProvider`。
     * Windows Search / 防毒掃描可能會在背景意外觸發 `FETCH_DATA` 水合。
   * **適合用於 V2 進階歷史擴充**：
     * 若未來要暴露 **數百至數千筆 Ditto 歷史圖片/文字** 而不想預先全部解碼轉存到磁碟，可在特定歷史子資料夾掛載 `CfRegisterSyncRoot` + `CF_POPULATION_POLICY_PARTIAL`，透過 `CF_CALLBACK_TYPE_FETCH_PLACEHOLDERS` 與 `CF_CALLBACK_TYPE_FETCH_DATA` 實現 **0-byte 佔位、點擊開啟才即時轉檔水合**。

3. **Shell Namespace Extension (`IShellFolder`) 評估**
   * 需撰寫 In-Proc COM DLL 並注入所有呼叫 `IFileOpenDialog` 的外部軟體行程（Chrome、LINE、Discord、Office 等），開發複雜度高且穩定性風險大，**不建議採用**。

---

### 1.2 歷史剪貼簿來源可行性：`Win+V` vs. Ditto

| 比較項目 | Windows 系統剪貼簿 (`Win+V`) | Ditto Clipboard Manager | 自建 Live 監聽 (`AddClipboardFormatListener`) |
| :--- | :--- | :--- | :--- |
| **支援複製檔案 (`CF_HDROP`)** | ❌ **不支援**（檔案總管 `Ctrl+C` 不會進入 `Win+V`） | ✅ **完整支援**（記錄 `CF_HDROP` 與路徑清單） | ✅ **完整支援** |
| **支援圖片 / 截圖** | ✅ 支援（`Bitmap`，上限 4MB） | ✅ 完整支援（`CF_DIB` / `PNG`） | ✅ 完整支援 |
| **支援背景靜默讀取歷史** | ❌ **禁止**（`Clipboard.GetHistoryItemsAsync()` 嚴格要求 **Package Identity + 前景焦點視窗**，背景呼叫回傳 `AccessDenied`） | ✅ **完全可行**（讀取本地 SQLite `Ditto.db`） | ✅ **完全可行** |
| **本地資料庫開放性** | ❌ 無公開 DB（舊 `ActivitiesCache.db` 於 Win11 已棄用，現由 `cbdhsvc` 內部管理） | ✅ 標準 SQLite（`Main` 與 `Data` 資料表） | ✅ 自管記憶體/輕量索引 |
| **結論** | **不適合作為核心背景來源** | **核心歷史來源（有安裝 Ditto 時優先接入）** | **必備基礎來源（保證無 Ditto 也能運作）** |

---

## 2. 系統整體架構

```text
+-------------------------------------------------------------------------+
|                       1. 資料來源層 (Clipboard Sources)                   |
|                                                                         |
|  [Live Clipboard Listener]            [Ditto DB Adapter]                |
|  - Win32 AddClipboardFormatListener   - 偵測 Ditto.db (安裝/Portable/Store)|
|  - 捕獲 CF_HDROP / CF_DIB / PNG / Text - FileSystemWatcher 監聽異動     |
|  - 維護內建最近 N 筆歷史緩衝           - SQLite Read-Only (支援 WAL 模式) |
+------------------------------------+------------------------------------+
                                     | 標準化 ClipEntry 模型
                                     v
+-------------------------------------------------------------------------+
|                       2. 核心投影引擎 (Projection Engine)                 |
|                                                                         |
|  - 去重 / 失效驗證（確認 CF_HDROP 來源檔案路徑仍存在）                   |
|  - 序號與時間命名規範（如 00_[目前]_report.pdf.lnk / 01_截圖_143022.png） |
|  - Phase 1 實體投影策略：                                               |
|      * 檔案 (CF_HDROP) -> 建立 .lnk 捷徑 (IShellLinkW) 或 Hardlink       |
|      * 圖片 (CF_DIB/PNG) -> 非同步編碼為 .png 快取 (LRU 上限自動淘汰)    |
|      * 文字 (可選) -> 轉存 .txt                                         |
|  - 變更後呼叫 SHChangeNotify(SHCNE_UPDATEDIR) 即時刷新對話框清單          |
+------------------------------------+------------------------------------+
                                     | 投影至本機 Root 目錄
                                     v
+-------------------------------------------------------------------------+
|                       3. Windows Shell 整合與常駐 UI                     |
|                                                                         |
|  - Registry CLSID + NameSpace 註冊 -> 出現於所有軟體「選擇檔案」左側導航欄 |
|  - System Tray 常駐程式 -> 來源切換、歷史上限、隱私暫停、一鍵清除快取    |
+-------------------------------------------------------------------------+
```

---

## 3. 詳細模組規格

### 3.1 Windows Shell 左側導航欄註冊（Registry 規格）

透過寫入 `HKEY_CURRENT_USER`（無需管理員權限即可 per-user 安裝與解除）：

1. **建立自訂 CLSID**（`{YOUR-CLIPPICKER-GUID}` 為專案固定的唯一 GUID）：
   * `HKCU\Software\Classes\CLSID\{GUID}`
     * `(Default)` = `"ClipPicker"`（或可設定自訂顯示名稱）
     * `System.IsPinnedToNameSpaceTree` (`DWORD`) = `1`
     * `SortOrderIndex` (`DWORD`) = `0x42`（控制左側欄排序位置）
   * `HKCU\Software\Classes\CLSID\{GUID}\DefaultIcon`
     * `(Default)` = `"<InstallDir>\ClipPicker.exe,0"`
   * `HKCU\Software\Classes\CLSID\{GUID}\InProcServer32`
     * `(Default)` = `"%SystemRoot%\system32\shell32.dll"`
     * `ThreadingModel` = `"Both"`
   * `HKCU\Software\Classes\CLSID\{GUID}\Instance`
     * `CLSID` = `"{0E5AAE11-A475-4c5b-AB00-C66DE400274E}"`（Windows Shell File System Folder）
   * `HKCU\Software\Classes\CLSID\{GUID}\Instance\InitPropertyBag`
     * `Attributes` (`DWORD`) = `0x11`（可視需求搭配 `ShellFolder` 旗標）
     * `TargetFolderPath` (`REG_SZ`) = `"%LOCALAPPDATA%\ClipPicker\Root"`
   * `HKCU\Software\Classes\CLSID\{GUID}\ShellFolder`
     * `FolderValueFlags` (`DWORD`) = `0x00080000` (`524288` / `SFGAO` 相關容器旗標)
     * `Attributes` (`DWORD`) = `0xF080004D`
2. **釘選到桌面命名空間樹**：
   * `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{GUID}`
     * `(Default)` = `"ClipPicker"`
3. **動態刷新 / 解除註冊**：
   * 變更 `System.IsPinnedToNameSpaceTree` 或移除鍵值後，呼叫 `SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero)` 立即生效。

---

### 3.2 Ditto 資料庫讀取器 (`Ditto.db`)

#### 自動路徑探索順序
1. 使用者設定的手動路徑（優先）
2. 標準安裝版：`%APPDATA%\Ditto\Ditto.db`
3. Microsoft Store 版：`%LOCALAPPDATA%\Packages\60145ScottBrogden.ditto-cp*\LocalCache\Local\Ditto_WindowsApp\Ditto.db`
4. 執行中 `Ditto.exe` 行程的可執行檔同層目錄（涵蓋免安裝 Portable 版）

#### 資料表關聯與查詢邏輯
* **`Main`**：`lID` (PK), `lDate` (Unix Epoch 秒), `mText` (文字摘要), `lDontAutoDelete`
* **`Data`**：`lID` (PK), `lParentID` (FK -> `Main.lID`), `strClipBoardFormat`, `ooData` (BLOB)

查詢最近 $N$ 筆包含檔案或圖片的紀錄：
```sql
SELECT m.lID, m.lDate, m.mText, m.clipOrder, d.strClipBoardFormat, d.ooData
FROM Main m
JOIN Data d ON d.lParentID = m.lID
WHERE d.strClipBoardFormat IN ('CF_HDROP', 'CF_DIB', 'CF_DIBV5', 'PNG', 'CF_UNICODETEXT')
ORDER BY m.lDate DESC, m.lID DESC
LIMIT @Limit;
```

#### SQLite 連線與 WAL 併發原則
* Ditto 預設多採用 SQLite **WAL 模式**（會產生 `Ditto.db-wal` 與 `Ditto.db-shm`）。
* 連線字串使用 `Data Source={path};Mode=ReadOnly;`（**不可**加 `Cache=Shared`，因 SQLite 官方明確指出共用快取與 WAL 混用容易導致 `database is locked`），並實作短延遲 Retry 處理偶發 `SQLITE_BUSY`。
* 透過 `FileSystemWatcher` 監聽 `Ditto.db` 與 `Ditto.db-wal` 的 `LastWrite` 事件（搭配 200ms Debounce）觸發增量同步。

#### 二進位格式解析細節
1. **`CF_HDROP` (`DROPFILES` C 結構)**：
   * 前 20 bytes 為 `DROPFILES` Header：
     * `pFiles` (`uint32`, offset 0)：檔名清單起始位移（通常為 `20`）
     * `pt.x`, `pt.y` (`int32`, offset 4, 8)
     * `fNC` (`bool/int32`, offset 12)
     * `fWide` (`bool/int32`, offset 16)：`1` 代表 UTF-16LE，`0` 代表系統 ANSI Code Page
   * 從 `pFiles` 位移開始讀取以單一 `\0` 分隔、雙 `\0\0` 結尾的多個檔案路徑（單次 `Ctrl+C` 多個檔案時需全部展開）。
2. **`CF_DIB` / `CF_DIBV5`**：
   * Clipboard / Ditto 儲存的 DIB 缺少 14-byte `BITMAPFILEHEADER` (`"BM"`, totalSize, reserved, pixelDataOffset)。
   * 補上 `BITMAPFILEHEADER` 並計算色彩盤與 `biBitCount` 位移後，即可直接透過 WIC / `SkiaSharp` / `System.Drawing` 解碼並另存為標準 `.png`。
3. **`PNG`**：
   * 驗證魔術位元組 (`89 50 4E 47`) 後直接輸出為 `.png`。

---

### 3.3 投影目錄結構與命名規範（支援三種佈局模式可切換）

投影根目錄 `%LOCALAPPDATA%\ClipPicker\Root` 支援於設定中切換三種模式（預設為 **A：扁平展開**）：

1. **模式 A（預設）：扁平單層展開 (`Flat`)**
   * 所有近期檔案與圖片直接置於根目錄，點擊左側導航欄即可一次瀏覽，無需切換子資料夾；`desktop.ini` 設為 `FolderType=Generic`。
   ```text
   ClipPicker\Root\
   ├── 00_091205_[檔案]_合約終版.pdf
   ├── 01_091022_[截圖]_螢幕擷取.png
   ├── 02_090510_[資料夾]_Project.v2.lnk
   └── 03_084005_[文字]_snippet.txt       <-- （選配，預設關閉）
   ```

2. **模式 B：最新置頂＋分類子資料夾 (`CategorizedFolders`)**
   * 根目錄保留最新一批項目，其餘依類型歸檔至子資料夾：
   ```text
   ClipPicker\Root\
   ├── 00_091205_[檔案]_合約終版.pdf
   ├── 歷史複製檔案\
   ├── 歷史資料夾\
   ├── 歷史截圖與圖片\
   └── 剪貼簿文字\
   ```

3. **模式 C：扁平單層＋圖片檢視模板 (`FlatPicturesTemplate`)**
   * 與模式 A 相同的扁平檔案佈局，但將 `desktop.ini` 的 `FolderType` 設為 `Pictures`，引導檔案對話框優先以大縮圖／圖片模板呈現，並可搭配使用者手動在右鍵「群組依據 → 類型」進行分群。

* **時間序前綴 (`00_`, `01_`, `02_`)**：確保無論「選擇檔案」對話框預設採用檔名排序還是修改時間排序，最新的剪貼簿項目永遠排在最前面。
* **狀態標記**：對於 `CF_HDROP` 路徑，投影前必先檢查 `File.Exists(path)`（過濾無效或已刪除路徑），避免顯示死連結。

---

## 4. 技術棧與專案結構

* **開發平台**：**C# / .NET 8 (Windows 10 1809+ / Windows 11)**
* **UI 框架**：WPF（系統匣 Tray Icon + 輕量設定視窗；內建 `System.Windows.Media.Imaging` WIC 編碼器，無第三方商業授權疑慮）
* **關鍵套件**：
  * `Microsoft.Windows.CsWin32`：自動生成 Win32 P/Invoke（`AddClipboardFormatListener`、`IShellLinkW`、`SHChangeNotify`、`CreateHardLink`）。
  * `Microsoft.Data.Sqlite`：唯讀讀取 `Ditto.db`（原生支援 WAL 模式）。
  * *(Phase 2 預留)* `Vanara.PInvoke.CldApi`：Cloud Filter API 封裝。

### 目錄結構

```text
ClipPicker/
├── ClipPicker.slnx
├── docs/
│   └── ARCHITECTURE.md
├── scripts/
│   ├── Register-NavPane.ps1        # 開發測試用：一鍵註冊左側導航欄
│   └── Unregister-NavPane.ps1      # 開發測試用：一鍵解除導航欄註冊
├── src/
│   ├── ClipPicker.Core/            # 核心商業邏輯與解析器（純類別庫）
│   │   ├── Models/
│   │   │   └── VirtualClipboardItem.cs
│   │   ├── Parsers/
│   │   │   ├── HdropParser.cs      # 解析 CF_HDROP (DROPFILES, 支援 UTF-16LE / ANSI)
│   │   │   └── DibConverter.cs     # 補上 14-byte BITMAPFILEHEADER 還原 BMP/PNG
│   │   └── Providers/
│   │       ├── DittoPathResolver.cs
│   │       └── DittoDbProvider.cs  # ReadOnly SQLite 查詢 Main + Data
│   ├── ClipPicker.Shell/           # Windows Shell Registry 註冊、.lnk/Hardlink 投影引擎
│   └── ClipPicker.BackgroundHost/  # System Tray 常駐宿主、Live 剪貼簿監聽與設定視窗
└── tests/
    └── ClipPicker.Core.Tests/      # xUnit 單元測試（二進位解析 & Ditto.db 測試）
```

---

## 5. 關鍵邊界條件與風險對策

| 風險 / 邊界場景 | 影響 | 對策 |
| :--- | :--- | :--- |
| **少數程式設定 `FOS_NODEREFERENCELINKS`** | 選取 `.lnk` 時會上傳 `.lnk` 本體而非目標檔案 | 設定提供 **投影模式切換**：`智慧模式（同磁碟建 Hardlink、跨碟建 .lnk）` / `純捷徑 (.lnk)` / `實體複製模式（上限檔案大小限制）`。 |
| **多檔一次複製 (`Ctrl+C` N 個檔)** | 單一剪貼簿項目含多筆路徑 | 解析 `DROPFILES` 迴圈展開全部路徑，使用同組時間前綴命名（如 `01_1430_fileA.png.lnk`、`01_1430_fileB.png.lnk`）。 |
| **同檔名覆蓋衝突** | 不同時間複製了同名的 `image.png` | 檔名加入序號與時間戳（或短內容 Hash），確保不互覆。 |
| **隱私資料保護** | 密碼管理器複製的文字或機密截圖不希望落地 | 1. 預設**不投影純文字**為 `.txt`；<br>2. Tray 選單提供一鍵「暫停擷取」與「清空快取」；<br>3. 支援 `Exclusion` 程式黑名單（比對前景視窗行程名稱如 KeePass / 1Password，偵測到時跳過捕獲）。 |
| **目標檔案已被刪除或位於斷線網路槽** | 點擊 `.lnk` 時「選擇檔案」報錯 | 投影與定期輪詢時檢查來源存在性（對 UNC 網路路徑設定短 Timeout 或非同步檢查以免卡住 UI）。 |

---

## 6. 分期實作路線圖 (Milestones)

### Milestone 1：專案骨架 + 核心解析器 & Ditto 讀取器（含單元測試）
- [x] 建立 `.NET 8` 方案與專案結構（`ClipPicker.Core`、`ClipPicker.Core.Tests`）及開發輔助腳本（`scripts/Register-NavPane.ps1` / `Unregister-NavPane.ps1`）。
- [x] 實作統一模型 `VirtualClipboardItem`、`HdropParser`（支援 `fWide` UTF-16LE 與 ANSI）、`DibConverter`（支援 `BITMAPFILEHEADER` 補齊與 `CF_DIB` / `CF_DIBV5` / `PNG` 處理）。
- [x] 實作 `DittoPathResolver` 與 `DittoDbProvider`（Read-Only SQLite WAL 查詢），並以單元測試驗證模擬 `Ditto.db` 提取。

### Milestone 2：Shell 導航欄掛載 + Live 剪貼簿投影原型
- [x] 建立 `ClipPicker.Shell` 與 `ClipPicker.BackgroundHost`。
- [x] 實作 `ShellNavRegistrar`：寫入/移除 `HKCU` CLSID 與 `Desktop\NameSpace` 註冊，驗證出現在檔案總管與瀏覽器「選擇檔案」左側導航欄。
- [x] 實作 `LiveClipboardWatcher`（`AddClipboardFormatListener`）與 `ProjectionEngine`（支援三種佈局模式、`.lnk` / Hardlink + PNG 落地 + `SHChangeNotify` 即時刷新）。

### Milestone 3：系統匣設定介面與穩定性打磨
- [x] 整合 `FileSystemWatcher` + Debounce 即時監聽 `Ditto.db` 異動。
- [x] 建立系統匣選單（切換佈局模式 A/B/C、啟用/停用導航欄釘選、暫停監聽、立即重整、清空快取、開機自動啟動、開啟設定）。
- [x] 實作設定持久化（保留筆數上限、投影模式 `.lnk`/Hardlink/Copy、自訂檔名格式範本、是否包含文字、排除清單）、自我複製路徑過濾與清理邏輯。

### Milestone 4（選配進階）：Cloud Filter API (`cfapi`) 按需水合
- [ ] 為海量歷史圖片/文字建立 `CfRegisterSyncRoot` 實驗子目錄，實作 `FETCH_PLACEHOLDERS` 與 `FETCH_DATA`。
- [ ] 實作並註冊 `IThumbnailProvider` COM 元件，確保佔位符不水合也能於對話框正常預覽縮圖。

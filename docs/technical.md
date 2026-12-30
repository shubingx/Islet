# 技術

技術棧、各服務的實作方式、檔案格式與參數。整體分工見[架構](architecture.md)。

## 技術棧

| 項目 | 選擇 | 用途 |
| --- | --- | --- |
| 語言與執行環境 | C#、.NET 10（`net10.0-windows10.0.19041.0`） | 主程式 |
| UI | WPF | 透明、置頂的視窗與動畫 |
| 媒體 | WinRT `GlobalSystemMediaTransportControlsSessionManager`（SMTC） | 讀取與控制播放 |
| 通知 | WinRT `UserNotificationListener` | 讀取通知中心 |
| 效能 | PDH 效能計數器、`GlobalMemoryStatusEx` | CPU、GPU、磁碟、網路、記憶體 |
| 視窗行為 | Win32（P/Invoke） | 點擊穿透、游標位置、全螢幕偵測、系統匣圖示 |
| 儲存 | `System.Text.Json` | 設定與待辦 |
| 發佈 | self-contained 單一執行檔、GitHub Actions | 見[打包與發佈](packaging.md) |

沒有 NuGet 套件。新增套件前的規定見[規範](conventions.md#相依套件)。

## 島視窗

程式：`Shell/IsletWindow.xaml(.cs)`

- 無邊框、透明、置頂、不顯示在工作列；`WS_EX_TOOLWINDOW` 讓它不出現在 Alt+Tab。
- **點擊穿透**用 `WS_EX_TRANSPARENT` 開關。穿透時視窗收不到滑鼠事件，所以 `HoverPoll` 每 30 毫秒用 `GetCursorPos` 判斷游標是否在島上。
- **沒有設 `WS_EX_NOACTIVATE`**：加上去待辦輸入框就不能打字。代價是點擊展開的島會搶走焦點（SH-10）。
- 視窗比島大一圈，留給陰影與彈簧超出的部分，每次換狀態都重新置中。整體大小由 `UiScale` 控制，正常是 `1.0`。
- 自動隱藏時，`HoverPoll` 改成偵測游標是否在 `y = 0` 那一列。

### 彈簧動畫

`Shell/SpringAnimator.cs` 在 WPF 的每一格畫面用固定的 1/240 秒小步計算，可以同時動多個值。中途改變目標時保留速度，所以被打斷也不會頓一下。剛性越高越快，阻尼越高越不晃。

| 動作 | 剛性／阻尼 |
| --- | --- |
| 變大 | 950／46 |
| 變小 | 1500／66 |
| 滑出畫面下沉 | 210／16.8 |
| 收回上緣 | 170／26 |

水滴動畫改的是島實際的寬、高與圓角，不用縮放，內容才不會被壓扁；頸部由 `DrawNeck` 另外畫。效果強弱由 `SpreadAt`、`NeckLength`、`NeckWidth`、`NeckFlare` 調整。

## 全螢幕偵測

程式：`Services/FullscreenWatcher.cs`

每 0.5 秒檢查前景視窗，連續兩次都蓋滿主螢幕才算全螢幕。只讀視窗的位置、樣式、類別與所屬行程，**不讀標題與內容**。以下不算：

- 桌面、工作列、Alt+Tab、開始功能表、搜尋等系統畫面。
- 有標題列的最大化視窗：工作列設成自動隱藏時，它也會蓋滿螢幕。
- 被系統遮蔽（cloaked）的視窗，以及 Islet 自己。

使用者改用另一個螢幕時，只要原本的全螢幕視窗還蓋著主螢幕，就維持隱藏。

## 媒體

程式：`Services/MediaService.cs`

- 選擇來源的順序：先找正在播的（原本顯示的來源優先，再來是系統目前的工作階段）；都沒在播時，停留在原本的來源。
- 進度從 `LastUpdatedTime` 推算到現在，並考慮播放速度。
- 瀏覽器不會說明是哪個網站在播，所以比對視窗標題是否同時包含「YouTube」與歌名。播放的分頁不是該視窗目前顯示的分頁時，只能顯示瀏覽器名稱。
- 封面縮小成 24 × 24 後，以飽和度加權平均算出強調色。

## 通知

程式：`Services/NotificationService.cs`、`NotificationFilter.cs`、`AppIcons.cs`

- **用輪詢而不是事件**：`NotificationChanged` 只有打包過的 App 能用，而且對桌面程式不可靠。每 1.5 秒讀一次。
- **新舊判斷只用 `UserNotification.Id`**。
- **權限**：`Denied` 是使用者關閉，之後每 5 秒重試，打開後不用重新啟動；`Unsupported` 是這個 Windows 版本要求套件身分。
- **過濾**：桌面 App 比對名稱與 AUMID；瀏覽器通知只放行 `SocialSites` 的網站。Chrome 不一定附上網址，沒有時依序找內文裡的網址與品牌名稱。比對以單字開頭為準，`line` 不會符合 `Online`。
- **圖示**依序找：exe 旁的 `Assets\AppIcons\`、編譯進 exe 的圖、已安裝 App 的圖示、字母。
- 點擊通知用 `shell:AppsFolder\<AUMID>` 開啟 App。

要新增社群 App，改 `NotificationFilter` 的 `SocialApps` 或 `SocialSites`；需要內建圖示時照 [`Assets/AppIcons/README.md`](../Assets/AppIcons/README.md) 加圖。

## 效能

程式：`Services/PerformanceService.cs`、`ViewModels/PerformanceViewModel.cs`

- 只在展開且停在效能頁時，每秒在背景取樣一次。第一次只用來建立基準，所以約 1 秒後才有數字。
- CPU 用 `% Processor Utility`（跟工作管理員相同），沒有時用 `% Processor Time`。
- GPU 把同一個引擎上所有行程的用量加總，取最忙的引擎；磁碟取最忙的實體磁碟。
- 用 `PdhAddEnglishCounter`，中文 Windows 也能找到計數器。

## 時間

- 畫面上的時鐘與音樂進度每秒更新。
- `MinuteClock` 在每分鐘整點觸發；電腦睡醒或系統時間改變時立刻觸發。待辦的顯示文字與提醒都靠它。
- 計時器用 `Stopwatch` 計算經過時間，不是累加次數，所以 UI 忙碌時也準。

## 資料檔案

全部在 `%LOCALAPPDATA%\Islet\`：

| 檔案 | 內容 |
| --- | --- |
| `settings.json` | 設定 |
| `todos.json` | 待辦 |
| `home-wallpaper` | 首頁圖片的複本，沒有副檔名 |
| `update\` | 下載中或已驗證的新版 |
| `islet.log` | 錯誤與更新記錄 |

設定與待辦都先寫 `.tmp` 再取代原檔，避免寫到一半當機把檔案弄壞。模式、勿擾、固定展開、計時器與通知列表都不存檔，重新啟動後回到預設。

### settings.json

欄位名稱是 PascalCase，列舉存成文字。

| 欄位 | 預設 | 範圍 |
| --- | --- | --- |
| `General.HoverDelayMs` | 400 | 0–2000 |
| `General.CollapseDelayMs` | 150 | 0–3000 |
| `General.ResetPageOnExpand` | `false` | |
| `General.AutoHide` | `false` | |
| `General.HideInFullscreen` | `true` | |
| `Home.Background` | `Image` | `Image`、`Color`、`MusicCover` |
| `Home.Fit` | `Fill` | `Fill`、`Fit`、`Stretch` |
| `Home.Color` | `#FF1F3A5F` | `#RRGGBB` 或 `#AARRGGBB` |
| `Home.Dim` | 0 | 0–80（%） |
| `Home.Blur` | 0 | 0–30 |
| `Todo.DeleteGesture` | `Both` | `Swipe`、`Throw`、`Both` |
| `Todo.SwipeFullDelete` | `true` | |
| `Update.AutoCheck` | `true` | |
| `Update.SkippedVersion` | 空字串 | 例如 `0.5.0` |
| `Pages[]` | 六頁全開 | `Id`：`home`、`music`、`notif`、`todo`、`timer`、`perf`；`Enabled` |

`SettingsService.Normalize` 會補上缺少的欄位、修正超出範圍的值、移除不認得的分頁並補上新的分頁。整個檔案讀不出來時改用預設值，**下次存檔會蓋掉壞掉的檔案**。

開機自動啟動不在這裡，而是登錄檔 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Islet`，值是 exe 的完整路徑。

### todos.json

```json
{
  "version": 1,
  "items": [
    {
      "id": "3f2a9c…",
      "text": "繳報告",
      "done": false,
      "createdAt": "2026-12-04T20:22:00+08:00",
      "completedAt": null,
      "due": "2026-12-05T09:00:00+08:00",
      "dueHasTime": true
    }
  ]
}
```

| 欄位 | 說明 |
| --- | --- |
| `version` | 檔案格式版本，目前是 1 |
| `id` | 固定識別碼；兩筆待辦的文字可能相同，不能用文字辨識 |
| `completedAt` | 完成時間；取消完成時清空 |
| `due` | 到期時間，一律存帶時區的絕對時間；沒設是 `null` |
| `dueHasTime` | `false` 表示只有日期，`due` 是那天的 00:00 |

- 陣列順序不代表顯示順序。
- 不認得的欄位會忽略，缺少的給預設值，所以之後可以加欄位。
- 讀不出來時，原檔改名為 `todos.corrupt.json`（已存在則加上時間），從空清單開始。

## 更新

程式：`Services/UpdateService.cs`、`ViewModels/UpdateViewModel.cs`

1. **檢查**：讀 GitHub 的 `releases/latest`。啟動 20 秒後查一次，之後每 24 小時一次。只接受比目前新的 `vX.Y.Z`。送出的只有 User-Agent `Islet/<版本>`。
2. **下載**：存到 `update\`，邊下載邊計算 SHA-256。
3. **驗證**：SHA-256 要等於 GitHub 提供的 digest（沒有時用 `SHA256SUMS.txt`），exe 的檔案版本要等於 tag。任一項不符就刪除；拿不到校驗值時不在程式內更新。
4. **替換**：Windows 允許執行中的 exe 改名，所以先把 `Islet.exe` 改成 `Islet.exe.old`，再放入新檔並帶 `--restart` 啟動。路徑不變，開機啟動照常。
5. **失敗**：放入新檔或啟動失敗時改回原檔。
6. **清理**：新版啟動 30 秒後刪除 `.old` 與用不到的下載。

exe 旁有 `Islet.dll` 時視為開發版本，只能檢查，不能安裝。更新依賴的 Release 規則見[打包與發佈](packaging.md#發佈規則)。

## 單一執行個體

`Services/SingleInstance.cs` 用具名 Mutex 判斷是否已在執行，用具名事件通知原本那份。名稱都在 `Local\` 之下，每個登入工作階段各自一份。

## 系統匣圖示

`Shell/TrayIcon.cs` 用 `Shell_NotifyIcon` 加圖示，選單是 WPF 的 `ContextMenu`。

- 用一個看不見的一般視窗接收點擊，不能用 message-only 視窗，否則收不到 `TaskbarCreated`；檔案總管重新啟動後要靠它把圖示加回來。
- 開選單前要先 `SetForegroundWindow`，否則點別的地方時選單不會關。

## 待辦拖曳

`Shell/TodoDragController.cs`：移動 6 px 以上才算拖曳。左滑超過一半、或快速往左甩就刪除。拿起來時，用另一個視窗顯示該列的快照，因為島會裁切自己的內容。

## 規劃中：腳本系統

以下是草案，**還沒有實作**，需求見 [SC-1 到 SC-3](requirements.md#自訂腳本sc)。

- 引擎預計用 Jint（純 .NET 的 JavaScript 直譯器）。加入前要先確認授權，並實測時間與記憶體限制。
- 每個腳本放在 `%LOCALAPPDATA%\Islet\extensions\<腳本 ID>\`，包含 `manifest.json` 與 `main.js`。
- 可以做的事：新增卡片、訂閱事件（換歌、通知到達、模式切換、定時器）、發提示、開啟連結或程式、儲存自己的設定。

```json
{
  "id": "com.example.hello-card",
  "name": "Hello Card",
  "version": "1.0.0",
  "main": "main.js",
  "permissions": ["network", "notifications.write"],
  "triggers": ["interval:15m", "event:music.changed"]
}
```

| 欄位 | 規則 |
| --- | --- |
| `permissions` | 第一次載入時列給使用者確認；沒列出的一律拒絕 |
| `triggers` | 什麼時候喚醒；沒有觸發時不佔資源 |

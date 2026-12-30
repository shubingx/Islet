# 架構

程式怎麼分工、資料怎麼流動、狀態怎麼切換。各服務的實作細節見[技術](technical.md)。

## 總覽

單一 WPF 專案 `Islet.csproj`，沒有 NuGet 套件，沒有背景服務；所有功能都在一個行程裡。

```mermaid
flowchart TB
    subgraph UI["畫面"]
        IW["Shell/IsletWindow<br>島視窗、狀態切換、隱藏"]
        SW["Shell/SettingsWindow<br>設定視窗"]
        TI["Shell/TrayIcon<br>系統匣圖示"]
        CT["Controls/<br>圓環、時間膠囊、捲動"]
    end
    subgraph VM["ViewModels"]
        MV["MainViewModel<br>（含 Timer、Perf）"]
        SV["SettingsViewModel"]
        UV["UpdateViewModel"]
    end
    subgraph SVC["Services"]
        MS["Media / Notification / Performance"]
        ST["Settings / TodoStore / Wallpaper"]
        US["Update / Startup / SingleInstance"]
        FW["FullscreenWatcher / MinuteClock"]
    end
    WIN["Windows：SMTC、通知中心、PDH、Win32、登錄檔"]
    DATA["%LOCALAPPDATA%\Islet"]
    GH["GitHub Releases"]

    TI --> IW
    TI --> WIN
    IW --> MV
    SW --> SV
    IW --> CT
    IW --> FW
    IW --> UV
    SV --> MV
    SV --> UV
    SV --> ST
    SV --> US
    MV --> MS
    MV --> ST
    UV --> US
    MS --> WIN
    FW --> WIN
    US --> WIN
    ST --> DATA
    US --> GH
```

## 目錄

| 目錄 | 責任 |
| --- | --- |
| `App.xaml(.cs)` | 進入點、單一執行個體、全域例外處理、記錄檔 |
| `Shell/` | 島視窗與設定視窗、系統匣圖示、彈簧動畫、待辦拖曳、Win32 宣告 |
| `ViewModels/` | 畫面狀態與使用者動作；`Main` 擁有 `Timer` 與 `Perf` |
| `Services/` | 讀寫 Windows、檔案與網路 |
| `Controls/` | 可以重複使用的自訂控制項 |
| `Models/` | 待辦、通知、曲目，以及到期時間的文字 |
| `Themes/` | `Dark.xaml` 色彩令牌、`Controls.xaml` 控制項樣式 |
| `Assets/` | App 圖示、品牌圖、通知用的社群圖示 |

## 分工原則

- **Service 不碰畫面元素**，用事件把結果交出去，並保證事件在 UI 執行緒上發生（`SingleInstance` 的重複啟動通知例外，由 `App` 轉回 UI 執行緒）。
- **ViewModel 決定要顯示什麼**，不知道視窗的大小與位置。需要提示時發出 `PeekRequested`，由視窗決定能不能顯示。
- **視窗負責狀態切換、滑鼠判斷與動畫**，這些都跟實際的螢幕位置有關。
- **共用一份的服務用靜態類別**：`SettingsService`、`TodoStore`、`UpdateService`、`StartupService`、`WallpaperService`、`MinuteClock`、`SingleInstance`。需要控制生命週期的才建立實例：`MediaService`、`NotificationService`、`PerformanceService`、`FullscreenWatcher`。
- 沒有依賴注入與事件匯流排。目前的規模直接呼叫比較容易看懂。

`MediaService`、`PerformanceService`、`AppIcons`、`SettingsWindow` 和 `TrayIcon` 自己宣告用到的 Win32 函式；其他的集中在 `Shell/NativeMethods.cs`。

## 啟動與結束

```mermaid
sequenceDiagram
    participant U as 使用者
    participant A as App
    participant S as SingleInstance
    participant W as IsletWindow
    U->>A: 執行 Islet.exe
    A->>S: TryAcquire
    alt 已經有一份在執行
        A->>S: SignalRunningCopy
        S-->>W: Nudge（原本的島彈一下）
        A->>A: 結束
    else 取得鎖
        A->>A: 註冊例外處理、排定清理舊版檔案
        A->>W: 建立並顯示
        W->>W: 建立 MainViewModel，載入待辦、連接媒體與通知
        A->>A: 20 秒後第一次自動檢查更新
    end
```

- 設定在第一次用到 `SettingsService.Current` 時載入。
- 結束時 `OnExit` 會把還沒寫入的設定與待辦存檔，移除系統匣圖示，再釋放鎖。
- 更新後重新啟動會帶 `--restart`，新的一份最多等舊的 10 秒，而不是當成重複開啟。

## 島的狀態

`IsletWindow` 用 `IsletState` 表示大小：`Idle`（收合）、`Peek`（提示）、`Expanded`（展開）。

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Peek: PeekRequested
    Idle --> Expanded: 停留達到延遲、固定展開
    Peek --> Idle: 4 秒，滑鼠不在上面
    Peek --> Expanded: 停留達到延遲
    Expanded --> Idle: 滑鼠離開達到延遲、Esc
```

**隱藏與狀態分開**：`_hidden` 表示在畫面外或正在離開，三種狀態都可能從隱藏滑出來，所以不放進 `IsletState`。`_autoHide` 與 `_fullscreen` 是兩個獨立原因，只要其中一個成立（`StaysHidden`），原本要回到 `Idle` 的地方就改成滑出畫面。滑出後視窗也一併隱藏，並在畫面外先回到 `Idle`。

改這一段時要維持的條件：

- 只有 `Expanded` 會接收點擊，其他狀態與隱藏時都是點擊穿透。
- 變大時先放大透明視窗再播動畫；變小時等動畫結束才縮小視窗，否則島會被切掉。
- 任何會離開島的操作（選單、日曆、選圖、拖曳）進行中都算忙碌，不能收合；結束後要呼叫 `CollapseSoon`。
- 全螢幕期間 `HoverPoll` 停止，只由提示讓島出現。

## 資料流

### 一則通知

1. `NotificationService` 每 1.5 秒讀一次通知中心，用 `UserNotification.Id` 找出新的。
2. 轉成 `NotificationItem`：取出文字、判斷來源網站、交給 `NotificationFilter` 決定要不要留、找圖示。
3. 在 UI 執行緒發出 `Arrived`。`MainViewModel` 放進列表；內容完全相同的舊通知會被取代，而且不提示。
4. 沒開勿擾時設定提示內容並發出 `PeekRequested`，由 `IsletWindow` 顯示。

### 播放中的音樂

`MediaService` 監聽所有媒體工作階段的事件，合併 150 毫秒內的變動後讀一次快照，發出 `Changed`。來源 App 不會一直更新進度，所以 `MainViewModel` 從快照的時間往後推算，每秒更新畫面。

### 一次設定變更

`SettingsViewModel` 改 `SettingsService.Current`，再呼叫 `Update()`：修正超出範圍的值 → 發出 `Changed`，島立刻套用 → 400 毫秒內沒有其他變更才寫檔。

### 待辦

`TodoStore.Attach` 把檔案內容載入 `MainViewModel.Todos`，之後監聽集合與每個項目的變動，300 毫秒後寫檔。畫面直接顯示這個集合；排序用 `Move`，讓每列保留自己的狀態。

### 更新

`UpdateViewModel` 是共用的單一實例，島的齒輪小點與「關於」頁看同一份狀態：`Idle → Checking → Available → Downloading → Ready`。實際的檢查、下載與替換由 `UpdateService` 處理，細節見[技術：更新](technical.md#更新)。

## 執行緒

| 執行緒 | 工作 |
| --- | --- |
| UI 執行緒 | 畫面、所有 `DispatcherTimer`、設定與待辦的存取 |
| WinRT 回呼 | 媒體事件；立刻轉回 UI 執行緒 |
| 執行緒池 | 效能取樣、下載與計算校驗值的非同步工作、更新後的清理、重複啟動的通知 |

設定與待辦沒有鎖，只能在 UI 執行緒上改。

## 錯誤處理

- UI 執行緒的未處理例外：寫入記錄、每次執行最多跳一次錯誤視窗，然後繼續執行。
- 外部資料（通知、媒體、效能計數器、網路、檔案）讀取失敗：在該服務內處理，退回「沒有資料」的狀態。
- 待辦拖曳出錯：記錄後把該列還原，避免島卡住。
- 要給使用者看的更新錯誤用 `UpdateException`，訊息直接寫成可以顯示的中文。

## 規劃中的架構

正式版的方向是把 Windows 專屬的程式收到轉接層，讓核心邏輯可以單獨測試。**目前還沒開始拆**，新增功能時照上面的現況做。

```text
src/
├─ Islet.App/                 WPF 視窗與各分頁畫面
├─ Islet.Core/                事件、模組、模式、設定、儲存（不依賴 UI 與 Windows）
├─ Islet.Platform.Windows/    媒體、通知、視窗行為
├─ Islet.Modules.*/           時鐘、音樂、通知、待辦
├─ Islet.Scripting/           腳本宿主、API、manifest 驗證
└─ Islet.Packaging/           MSIX 打包
tests/                        單元測試
samples/hello-card/           範例腳本
```

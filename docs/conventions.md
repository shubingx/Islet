# 規範

開發時要遵守的規則。貢獻流程見[參與貢獻](../CONTRIBUTING.md)，發佈規則見[打包與發佈](packaging.md)。

## 開發環境

- Windows 10 2004（19041）以上或 Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Visual Studio 2026（勾選「.NET 桌面開發」）、VS Code + C# Dev Kit，或 JetBrains Rider

```powershell
git clone https://github.com/shubingx/Islet.git
cd Islet
dotnet build
dotnet run
dotnet run -- --preview-update   # 只有 Debug：不用真的 Release 就能看更新介面
```

同時只能執行一份 Islet。原本的那份會讓新的直接結束，也會鎖住 exe，讓建置失敗，要先結束它。

> [!IMPORTANT]
> 開發版跟平常使用的 Islet 共用 `%LOCALAPPDATA%\Islet\` 的設定與待辦。測試會改到資料的功能前，先備份這個資料夾。開發版也不要打開「開機時自動啟動」。

## 程式

- 啟用 nullable；不要用 `!` 掩蓋可能是 null 的情況。
- 名稱用英文；給使用者看的文字用台灣用語的繁體中文。
- 註解說明「為什麼」，不重複程式碼已經說明的事。
- 讀寫 Windows、檔案與網路的程式放 `Services/`，並用事件把結果交回 UI 執行緒。
- 外部資料一律當作可能失敗：在服務內處理，記錄用 `App.Log`，不要讓島停止運作。
- 記錄檔不寫通知內容。使用者回報問題時可能會附上它。
- 會存檔的資料先寫暫存檔再取代；新增欄位要有預設值，讓舊檔照樣能讀。
- 看不見的時候不更新：動畫、輪詢與取樣都要有停止的條件。

## 介面與 XAML

- 顏色一律用 `Themes/Dark.xaml` 的色彩令牌，控制項樣式放 `Themes/Controls.xaml`。
- 動畫先用 `Shell/SpringAnimator.cs`，環形圖用 `Controls/UsageRing.cs`，可捲動的清單用 `IsletScrollViewer` 樣式。
- **`DataTemplate` 裡宣告的 Transform 不能直接做動畫**：WPF 會凍結並共用它，修改時會丟例外，曾經讓程式卡死。要在程式碼裡替每一列建立，做法見 `TodoDragController.Front`。
- XAML 註解內不能有 `--`，分隔線用 `===== 標題 =====`。
- 會離開島的操作（彈出視窗、對話方塊、拖曳）要讓島維持展開，條件見[架構：島的狀態](architecture.md#島的狀態)。

## 隱私與資料來源

- 社群通知只讀 Windows 通知中心的文字，只在本機處理。
- 不用非官方 token 或爬蟲讀取 Discord、IG 等服務的資料。
- 新增任何網路連線前先討論，並更新使用說明的「隱私」。
- repo 是公開的：截圖、文件與測試資料不能出現真實帳號、姓名或對話。

## 相依套件

- 目前沒有 NuGet 套件。新增前先討論，並確認授權與 MIT 相容。
- **不引入 GPL 類授權的套件**，也不複製其他專案的程式碼。參考其他專案時只看設計。
- 第一次加入套件時，一併建立 `THIRD-PARTY-NOTICES.md`。

## 授權與商標

- 程式以 [MIT 授權](../LICENSE)釋出，貢獻的程式碼使用相同授權。
- `Assets/AppIcons/` 的社群 App 標誌是各公司的商標，**不在 MIT 授權範圍內**，只用來標示通知來源。
- 「Dynamic Island／動態島」是 Apple 的產品名稱。文件要說明本專案與 Apple 及各服務的公司沒有關係，也不能暗示有合作。

## Git

- commit 訊息用 `type(scope): description`，英文、一行。常用的 type：`feat`、`fix`、`docs`、`refactor`、`chore`。
- 不同性質的改動拆成不同 commit；每個 commit 都要能編譯。
- 版本號：有新功能升 minor，只有修正升 patch。
- 不提交 `bin/`、`obj/`、`publish/` 與備份檔。

## 文件

- 功能有變動時，在同一個 PR 更新：
  - [需求](requirements.md)的狀態
  - [設計](design.md)的行為，以及[技術](technical.md)的格式或參數（有改到才更新）
  - [測試條件](testing.md)對應的項目
  - [使用說明](../USER_GUIDE.md)（使用者看得到的改動）
- 不替單一功能另外開文件。新功能的討論結論寫進上面的文件，選擇的原因寫進[決策紀錄](decisions.md)。
- `README.md` 只寫給一般使用者看，技術細節放 `docs/`。

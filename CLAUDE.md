# Islet

Windows 10/11 的「靈動島」：C# + WPF、.NET 10、單一專案 `Islet.csproj`，目前沒有任何 NuGet 相依套件，也沒有自動測試。維護者 shubingx，repo `shubingx/Islet`（公開，MIT）。

一律用繁體中文（台灣用語）回覆。

## 合作方式

- 維護者說「先看看」「先討論」「不要改」時，只讀程式、回報發現，等他決定後才動手。
- 較大的功能先討論設計、整理出共識，再分階段實作。每階段要能獨立編譯；做完就停下來，說明要測什麼，並附上建議的 commit 訊息，等他測完再繼續。
- **commit、push、打 tag 由維護者自己執行**，你只提供訊息和指令（PowerShell）。
- commit 訊息：`type(scope): description`，英文、一行就好、不用內文。不同性質的改動拆成不同 commit。
- 正式版（1.0）發佈前直接在 `main` 上開發，不開功能分支。
- 維護者會在筆電和桌機之間切換，開工前先看 `git status` 和是否落後 `origin/main`。

## 建置與除錯

```powershell
dotnet build
dotnet run
dotnet run -- --preview-update   # 只有 Debug：不用真的 Release 就能看更新介面
```

- 同時只能開一個 Islet。正在執行的那份會讓新的一份直接結束，也會鎖住 exe 讓 build／publish 失敗（`UnauthorizedAccessException`）。先請維護者結束它。
- 錯誤記錄在 `%LOCALAPPDATA%\Islet\islet.log`；設定、待辦也在同一個資料夾，那是維護者每天在用的真實資料。
- 改完 UI 一定要 `dotnet build`，再請維護者實際操作確認；手感和動畫只有他看得到。

## 程式慣例與地雷

- 顏色用 `Themes/Dark.xaml` 的色彩令牌；控制項樣式在 `Themes/Controls.xaml`。品牌色是青綠 `#5EE6C8`。
- 動畫用 `Shell/SpringAnimator.cs` 的彈簧，環形圖用 `Controls/UsageRing.cs`，先沿用再考慮新寫。
- `DataTemplate` 裡宣告的 Transform 等 Freezable 會被 WPF 凍結並共用，改它會丟例外，曾讓程式卡死無法結束。要動畫的 Transform 在程式碼裡逐列建立（見 `TodoDragController.Front`）。
- XAML 註解內不能有 `--`，分隔線用 `===== 標題 =====`。
- 通知用 `UserNotification.Id` 去重，不能用內容：網頁版 IG 的多則通知文字常常一模一樣。
- 收合與提示狀態是點擊穿透，靠 `HoverPoll` 輪詢游標判斷懸停。

## 界線

- 社群通知只讀 Windows 通知中心的文字，只在本機處理。不用非官方 token 或爬蟲去抓 Discord／IG 的資料。
- 新增套件前先跟維護者確認，且授權要相容；不引入 GPL 套件，也不複製其他專案的程式碼。
- repo 是公開的：截圖、文件、測試資料裡不能出現真實帳號或個人資料。

## 文件

| 要做什麼 | 先讀 |
| --- | --- |
| 看功能範圍與狀態、需求編號 | `docs/requirements.md` |
| 改行為、介面、樣式或動畫 | `docs/design.md` |
| 改島的狀態、隱藏、資料流 | `docs/architecture.md` |
| 改服務、存檔格式；腳本草案 | `docs/technical.md` |
| 決定改完要測什麼 | `docs/testing.md` |
| 程式、隱私、授權規範 | `docs/conventions.md` |
| 找之前的決定與原因 | `docs/decisions.md` |
| 已知問題、下一步 | `docs/roadmap.md` |
| 改版本號、發佈、改更新功能 | `docs/packaging.md`（規則不照做，使用者會更新失敗） |

文件與程式碼衝突時，以程式碼為準並修正文件。不替單一功能另外開文件，同一條規則只寫在一個地方。

功能有變動時，同步更新 `docs/` 裡受影響的文件和 `USER_GUIDE.md`（規則見 `docs/conventions.md` 的「文件」）。`README.md` 只寫給一般使用者看：做什麼、怎麼用、基本技術；技術細節放 `docs/`。

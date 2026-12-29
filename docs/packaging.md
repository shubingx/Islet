# 打包與發佈（維護者）

目前每個版本只發佈兩個檔案：單一執行檔 `Islet.exe`（不用安裝、不用另外裝 .NET）和校驗值檔 `SHA256SUMS.txt`。

Islet 的程式內更新（設定 › 關於）直接讀 GitHub Releases，**所以下面的發佈規則一定要遵守**，不然使用者會收不到更新，或被拒絕更新。

## 發佈規則

| 項目 | 規則 | 原因 |
| --- | --- | --- |
| 版本號 | 只改 `Islet.csproj` 的 `<Version>`，格式 `X.Y.Z` | 「關於」頁顯示的版本、跟 Release 比新舊，都是用這個 |
| Git tag | `vX.Y.Z`，跟 `<Version>` 一樣 | 更新功能從 tag 判斷最新版本；不是這個格式的 tag 會被略過 |
| 主程式檔名 | 固定 `Islet.exe` | 更新功能靠檔名找要下載的檔案 |
| 校驗值 | 一起上傳 `SHA256SUMS.txt` | GitHub 會自動替每個上傳的檔案附 SHA-256，這個檔是備援；兩者都拿不到時，程式不會在程式內更新，只提供下載頁連結 |
| 預先發佈 | 勾選「Set as a pre-release」的版本不會被提示 | 更新功能只看 `releases/latest`，也就是最新的正式版 |

> [!IMPORTANT]
> 程式下載完會檢查 `Islet.exe` 本身的檔案版本是否等於 tag。如果忘了改 `<Version>` 就上傳，使用者端會出現「下載的檔案版本不是 vX.Y.Z」並拒絕更新。

## 自動發佈（GitHub Actions）

推送 `vX.Y.Z` tag 時，[`.github/workflows/release.yml`](../.github/workflows/release.yml) 會在 GitHub 上自動做完下面的步驟 2～4，並且在每一步檢查版本號：

1. tag 必須是 `vX.Y.Z` 格式，tag 指到的 commit 也必須已經在 `main` 上。
2. 那個 commit 裡 `Islet.csproj` 的 `<Version>` 必須等於 tag（去掉 `v`）。
3. 編出來的 `Islet.exe` 檔案版本必須等於 tag。
4. 都通過才產生 `SHA256SUMS.txt`，並建立一個 **Release 草稿**，附上兩個檔案。

任何一項不符，workflow 就會失敗，不會建立 Release，錯誤訊息會寫哪裡不對。所以平常的發佈流程變成：

```powershell
# 1. 先用 PR 把 <Version> 改成新版本（例如 0.5.0），合併到 main
# 2. 合併後更新本機的 main，再打 tag 推上去
git switch main
git pull
git tag v0.5.0
git push origin v0.5.0
```

然後到 GitHub 的 Releases 頁找到 v0.5.0 的草稿，寫好更新說明，按 **Publish release**。

> [!NOTE]
> 如果 GitHub 上已經有同一個 tag 的 Release，workflow 不會覆蓋它，只會把編好的檔案留在那次執行的 Artifacts。
>
> 版本 PR 合併之前不要打 tag，不然 tag 會落在還沒改版本號的 commit 上，檢查會失敗。
>
> 檢查失敗時，修好之後要把 tag 移到新的 commit：`git tag -d v0.5.0`、`git push origin :refs/tags/v0.5.0`，再重新打 tag 推上去。

下面是手動發佈的步驟，GitHub Actions 不能用的時候照著做。

## 步驟

### 1. 改版本號

把 `Islet.csproj` 的 `<Version>` 改成新版本，例如 `0.4.0`，用 PR 合併到 `main`。commit 訊息：

```text
chore: bump version to 0.4.0
```

合併後更新本機的 `main`，下面的步驟都在這個 commit 上做：

```powershell
git switch main
git pull
```

### 2. 發佈單一執行檔

```powershell
dotnet publish -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o .\publish\win-x64
```

- **不要**再加 `-p:Version=…`，它會蓋掉 csproj 裡的版本號。
- 完成後在檔案總管對 `publish\win-x64\Islet.exe` 按右鍵 › 內容 › 詳細資料，確認「檔案版本」是 `0.4.0.0`。

### 3. 產生校驗值

```powershell
cd .\publish\win-x64
Get-FileHash .\Islet.exe -Algorithm SHA256 |
  ForEach-Object { "$($_.Hash.ToLower())  Islet.exe" } |
  Set-Content -Encoding ascii .\SHA256SUMS.txt
```

### 4. 打 tag、建立 Release

```powershell
git tag v0.4.0
git push origin v0.4.0
```

在 GitHub 選這個 tag 建立 Release，上傳 `Islet.exe` 和 `SHA256SUMS.txt`。

Release 的說明就是使用者在「關於」頁看到的更新說明。Markdown 的標題、條列、粗體會被轉成純文字和「•」，所以用簡單的格式寫就好，例如：

```markdown
## 新功能
- 設定的「關於」頁可以檢查與安裝更新

## 修正
- 「關於」頁顯示正確的版本號
```

### 5. 驗證程式內更新

建議每次發佈後馬上做一次，確認新版真的能被更新到。做法是在本機另外做一份「假裝是舊版」的 Islet，讓它更新到剛發佈的版本：

1. 結束正在執行的 Islet（右鍵 › 結束）。
2. 發佈一份版本號比較低的測試版到另一個資料夾。這裡是故意用 `-p:Version` 蓋掉版本號：

   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true `
     -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
     -p:Version=0.3.9 -o C:\Temp\IsletUpdateTest
   ```

3. 執行 `C:\Temp\IsletUpdateTest\Islet.exe`，打開設定 › 關於 › 檢查更新。
   - 應該出現「發現新版本 v0.4.0」和更新說明，島上的齒輪會亮青綠點。
4. 按「下載」，完成後按「重新啟動並更新」。
   - 島會消失再出現，「關於」頁顯示「版本 0.4.0」和「已更新到 v0.4.0」。
   - 測試資料夾裡會暫時多一個 `Islet.exe.old`，約 30 秒後自動刪除。
5. 測完把 `C:\Temp\IsletUpdateTest` 刪掉，再開回原本的 Islet。

> [!WARNING]
> 測試版**不要**打開「開機時自動啟動」，它會把開機啟動的路徑改成測試資料夾。如果不小心開了，回到原本那份 Islet 再開一次就會改回來。

也可以順便測失敗的情況：拔掉網路再按「檢查更新」，或把測試資料夾設成唯讀再按「重新啟動並更新」。兩種都應該顯示紅字原因，並提供 GitHub 下載頁的連結，原本的 `Islet.exe` 不受影響。

> [!NOTE]
> v0.3.0 以前的版本沒有更新功能，這些使用者要自己到 GitHub 下載一次新版。之後的版本就能在程式內更新了。發佈第一個有更新功能的版本時，記得在 Release 說明裡提醒這件事。

## 檔案大小與壓縮（待決定）

self-contained 的單一執行檔把 .NET 執行環境一起打包，目前約 166 MB，程式內更新每次都要下載整個檔案。

加上 `-p:EnableCompressionInSingleFile=true` 通常可以小一半左右，代價是每次啟動要先解壓縮，會慢一點。要不要開，請先實測：

```powershell
# 各發佈一份到不同資料夾
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish\plain
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\publish\compressed

# 比較大小
Get-Item .\publish\plain\Islet.exe, .\publish\compressed\Islet.exe | Select-Object Directory, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
```

各啟動幾次，比較島出現前要等多久。決定開的話，把它寫進步驟 2 的指令。

## 未來計畫

- **版本號自動化**（待決定）：
  - 讓 git tag 直接決定版本號（例如 MinVer 套件），或
  - 寫一個 `release.ps1`，把改版本號、publish、產生校驗值包在一起。
- **安裝精靈**：
  - MSIX 套件，或 Inno Setup 加 sparse package。
  - 兩者都能取得通知監聽需要的套件身分，也都需要程式碼簽章。
  - 安裝位置預設 `%LOCALAPPDATA%\Programs\Islet`，不需要系統管理員權限。
  - 有了安裝版之後，程式內更新要依照安裝方式挑對應的檔案（`UpdateService` 已經是依檔名挑選）。
- **程式碼簽章**：
  - 未簽章的程式會觸發 SmartScreen 警告。
  - 可以評估的方式：SignPath Foundation 這類開源免費簽章、Azure Trusted Signing、購買憑證，或上架 Microsoft Store。

## 發佈前檢查清單

- [ ] `<Version>`、tag、`Islet.exe` 的檔案版本三者一致
- [ ] Release 裡有 `Islet.exe` 和 `SHA256SUMS.txt`，而且沒有勾選 pre-release
- [ ] 照[步驟 5](#5-驗證程式內更新)從舊版成功更新到新版
- [ ] 在沒裝 .NET 的 Windows 10 和 Windows 11 上都能直接執行
- [ ] 100%、125%、150% 縮放與多螢幕下，版面都正確
- [ ] [測試條件](testing.md#發佈前)的發佈前項目都測過
- [ ] 有新增第三方套件時，`THIRD-PARTY-NOTICES.md` 已更新

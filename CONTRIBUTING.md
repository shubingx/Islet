# 參與貢獻

歡迎回報問題、提出點子、改善文件或送 PR。

## 回報問題

到 [Issues](https://github.com/shubingx/Islet/issues) 開一則新的，附上：

- Windows 版本（按 `Win + R` 輸入 `winver`）與 Islet 版本
- 重現步驟，以及預期和實際的結果
- 截圖；有錯誤時附上 `%LOCALAPPDATA%\Islet\islet.log`

附上前請先遮住個人資料。安全漏洞**不要開公開的 Issue**，請用 GitHub 的 [Private vulnerability reporting](https://github.com/shubingx/Islet/security/advisories/new)。

## 送 PR

1. 新功能或架構變更，先開 Issue 討論，避免做完才發現方向不同。
2. Fork 專案並建立分支。
3. 照[規範](docs/conventions.md)修改，並更新受影響的[文件](docs/README.md)。
4. 確認 `dotnet build` 沒有錯誤，並做完[測試條件](docs/testing.md#什麼改動要測什麼)裡對應的項目。
5. 開 PR，說明改了什麼、為什麼、測了哪些項目。介面改動請附截圖或錄影。

目前 PR 沒有自動檢查，所以請寫清楚測試結果。貢獻的程式碼會以 [MIT 授權](LICENSE)釋出。

請互相尊重、友善溝通。

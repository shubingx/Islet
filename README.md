<div align="center">

<img src="Assets/Branding/Islet-1024.png" width="120" alt="Islet 圖示">

# Islet

**羨慕 iPhone 的靈動島嗎？現在 Windows 也有了！**

音樂、社群通知、計時器、電腦效能，全部收進螢幕頂端的小膠囊。
不用切視窗，就能切歌、看訊息。

![平台](https://img.shields.io/badge/平台-Windows%2010%20%7C%2011-0078D4)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![狀態](https://img.shields.io/badge/狀態-測試版-orange)
![授權](https://img.shields.io/badge/授權-MIT-green)

[功能](#-功能) · [安裝](#-安裝) · [怎麼用](#️-怎麼用) · [技術](#️-用什麼做的) · [文件](docs/README.md)

</div>

> [!WARNING]
> 目前是 **測試版**，還沒有正式安裝檔，介面與設定之後都可能變動。

<!-- 之後放上截圖或 GIF：docs/images/preview.gif -->

## ✨ 這是什麼？

Islet 是一款給 Windows 10／11 用的「靈動島」。

平常它只是螢幕頂端的一顆小黑膠囊，顯示時間或正在播放的歌。換歌、收到訊息、計時結束時，它會彈一下告訴你。把滑鼠移上去，它就展開成完整的面板，用完會自己縮回去。

它不會擋到你：收合時點擊會直接穿透到下面的視窗，勿擾模式下也不會跳出提示。

## 🎯 功能

- 🏠 **首頁**：放你喜歡的圖片、純色，或目前播放歌曲的封面。
- 🎵 **音樂**：顯示歌名、封面和進度，可以播放、暫停、切歌、拖曳進度。支援 Spotify 和瀏覽器裡的 YouTube／YouTube Music。
- 💬 **社群通知**：只顯示 LINE、Discord、Messenger、Telegram 等聊天 App，以及 IG、FB 網頁版的通知，廣告和其他雜訊會被濾掉。點一下就打開原本的 App。
- ⏱️ **計時器**：倒數和碼錶，時間到會在島上提醒。
- 📊 **效能**：用圓環顯示 CPU、記憶體、GPU、磁碟的使用量，還有網路速度。
- ✅ **待辦**：隨手記下要做的事，可以用滾輪幫它設時間。快到期時收合的島會出現倒數圓環，到期前 10 分鐘和到期時會提醒你。往左滑或丟出島外就刪除，重開也不會不見。
- ⚙️ **設定**：開機自動啟動、展開速度、分頁要顯示哪些、排列順序。

各功能目前的完成度請看[需求與進度](docs/requirements.md)。

## 📥 安裝

**需求**：Windows 10 版本 2004（組建 19041）以上，或 Windows 11（x64）。

到 [Releases](https://github.com/shubingx/Islet/releases/latest) 下載 `Islet.exe`，放到固定的資料夾後雙擊執行，不用安裝，也不用另外裝 .NET。之後有新版本時，可以在設定 › 關於 直接更新。詳見[使用說明](USER_GUIDE.md#下載與安裝)。

想從原始碼執行的話，請照[開發環境](docs/conventions.md#開發環境)：

```powershell
git clone https://github.com/shubingx/Islet.git
cd Islet
dotnet run
```

## 🖱️ 怎麼用

| 動作 | 效果 |
| --- | --- |
| 滑鼠停在膠囊上 | 展開面板 |
| 滑鼠移開 | 自動收合 |
| 滾輪或下方圓點 | 切換分頁 |
| 齒輪按鈕 | 開啟設定 |
| 展開後按右鍵 | 勿擾、固定展開、模式、結束 |
| 點工作列右側的 Islet 圖示 | 設定、結束 Islet |

第一次使用通知功能時，Windows 會詢問是否允許 Islet 讀取通知，按「允許」即可。所有通知內容都只在你的電腦上處理，不會上傳。

### 🖼️ 示意圖

<!-- 截圖放法：把圖片存到 docs/images/ 底下，檔名對應下面各段的 src（也可自訂，記得同步改 src），再刪掉該段 <p> 區塊上下各一行的註解符號，圖片就會顯示出來。GIF 也可以。 -->

**① 平常：收合成小膠囊**

停在螢幕頂端中間，顯示時間或正在播放的歌。點它會直接穿透到下面的視窗。


<p align="center">
  <img src="docs/images/collapsed.png" width="159" alt="收合狀態">
</p>


**② 有事發生：彈一下**

換歌、收到訊息、計時結束時，膠囊會變寬顯示內容，幾秒後自己縮回去（勿擾模式下不會彈）。


<p align="center">
  <img src="docs/images/peek.png" width="375" alt="彈出通知">
</p>


**③ 滑鼠停上去：展開面板**

把滑鼠移到膠囊上就會展開，可以用滾輪或下方圓點切換分頁，右上角齒輪開啟設定。


<p align="center">
  <img src="docs/images/expanded.png" width="525" alt="展開面板">
</p>


**④ 音樂頁**

顯示歌名、歌手、封面和播放進度，可以播放、暫停、切歌，也能拖曳進度條。支援 Spotify 和瀏覽器裡的 YouTube／YouTube Music。


<p align="center">
  <img src="docs/images/music.png" width="525" alt="音樂頁">
</p>


**⑤ 效能頁**

用圓環顯示 CPU、記憶體、GPU、磁碟的使用量，下方是網路速度。


<p align="center">
  <img src="docs/images/performance.png" width="525" alt="效能頁">
</p>


**狀態切換流程**

```mermaid
stateDiagram-v2
    state "收合（小膠囊）" as Collapsed
    state "彈一下（顯示通知／換歌／計時結束）" as Peek
    state "展開（完整面板）" as Expanded

    [*] --> Collapsed
    Collapsed --> Peek: 有新事件
    Peek --> Collapsed: 幾秒後自動縮回
    Collapsed --> Expanded: 滑鼠停在膠囊上
    Expanded --> Collapsed: 滑鼠移開
    Expanded --> Expanded: 滾輪／圓點切換分頁
```

完整的操作方式和常見問題請看[使用說明](USER_GUIDE.md)。

## 🛠️ 用什麼做的

- **C# + .NET 10**：主程式
- **WPF**：透明、置頂的膠囊視窗和彈簧動畫
- **Windows 內建 API**：讀取播放中的媒體（SMTC）、讀取系統通知、讀取效能計數器（PDH）

技術細節請看[架構](docs/architecture.md)和[技術](docs/technical.md)。

## 📚 文件

- [使用說明](USER_GUIDE.md)：完整操作方式、安裝與更新、常見問題、隱私
- [參與貢獻](CONTRIBUTING.md)：回報問題、送 PR
- [技術文件](docs/README.md)：需求、設計、架構、技術、測試條件、規範

## 📜 授權

本專案以 [MIT 授權](LICENSE) 釋出，© shubingx。

「Dynamic Island／動態島」是 Apple 的產品名稱，Spotify、YouTube、LINE、Discord、Instagram 等名稱與商標屬於各自的擁有者，本專案與這些公司都沒有關係。

---

<div align="center">

如果你喜歡這個專案，給個 ⭐ 就是最大的鼓勵！

</div>

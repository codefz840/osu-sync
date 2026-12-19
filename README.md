# osu-sync

讓 **osu!lazer** 和 **osu!stable** 共用同一份遊戲資料：在其中一邊下載的圖譜、打出的成績和重播、建立的收藏夾和 skin，都會自動出現在另一邊。

- 開著放在系統匣就好，平常不用管它。
- 兩邊在同一顆硬碟時，圖譜檔案是共用的，幾乎不多佔空間。
- 你在一邊刪掉的圖譜，另一邊工具放進去的那份也會跟著刪掉；刪掉的東西先放進回收區保留 7 天。
- 介面有繁體中文、简体中文、English。

## 電腦需求

- **Windows 10／11（64 位元）** 或 **Linux（x64）**。單一執行檔，不用安裝，也不用另外裝 .NET。
- 同一台電腦上裝了 osu!lazer 和 osu!stable。Linux 上的 stable 透過 Wine 執行（例如 [osu-winello](https://github.com/NelloKudo/osu-winello)）。
- 兩個遊戲放在同一顆硬碟最省空間；不在同一顆的話會複製檔案，需要足夠的剩餘空間。
- 需要系統匣。Linux 上 KDE、waybar 等都可以；GNOME 要裝 AppIndicator 擴充功能。
- lazer 更新後如果改了資料庫格式，osu-sync 會先停止寫入並提示你，等 osu-sync 出新版再更新就好，資料不會壞掉。

## 怎麼用

到 [Releases](https://github.com/codefz840/osu-sync/releases) 下載你系統的版本，直接開啟：Windows 是 `osu-sync.exe`，Linux 是 `osu-sync`。第一次開啟會一步一步帶你設定。

Linux 下載後要先允許執行：在檔案管理員的「內容」勾選「允許執行」，或在終端機執行 `chmod +x osu-sync`。

**1. 選語言**

<img src="docs/images/1-hello.png" width="480">

**2. 確認遊戲資料夾**：通常會自動找到。找不到的話，把那個遊戲打開，這裡就會自動填入；也可以按「瀏覽…」自己選。

<img src="docs/images/2-folders.png" width="480">

**3. 看看會同步多少東西**：左邊是 stable 會多出什麼，右邊是 lazer 會多出什麼。下面可以勾選要同步哪幾類（圖譜、成績、收藏夾、skin），沒勾的就不會同步。確認沒問題就按「開始同步」。第一次同步時請先把兩個遊戲都關掉。

<img src="docs/images/3-ready.png" width="480">

如果有 skin 在兩邊都有、但內容不一樣，會先問你每個要以哪邊為準：

<img src="docs/images/3-skins.png" width="480">

**4. 同步中**：可以按「在背景繼續」關掉視窗，完成時會通知你。

<img src="docs/images/4-progress.png" width="480">

**5. 完成**：之後就在背景自動同步了。下面可以選要不要在登入時自動啟動 osu-sync。

<img src="docs/images/5-done.png" width="480">

### 平常

點系統匣的圖示可以打開主視窗。關掉視窗只是縮回系統匣；要完全結束，在系統匣選「結束」。

- **狀態**：現在有沒有同步好、最近同步了什麼。第一次同步後，這裡會問你要不要掃描 stable 原本的圖譜，把和 lazer 重複的檔案換成共用，省下更多空間。

  <img src="docs/images/6-status.png" width="560">

- **設定**：改遊戲資料夾、要同步哪些項目、介面語言、要不要登入時自動啟動。關掉的項目會停在現在的樣子；重新打開時，「狀態」頁會先列出要同步多少，確認後才開始。

  <img src="docs/images/7-settings.png" width="560">

- **回收區**：同步時刪掉的圖譜和 skin 會在這裡保留 7 天，可以還原。

### 小提醒

- 遊戲開著也能同步：在一邊下載的新圖譜會直接送進另一個開著的遊戲。成績、收藏夾和 lazer 的 skin 變動要等遊戲關掉才會寫進去，狀態頁會顯示還有多少在等。
- stable 開著時，新圖譜進來後在選歌畫面按 F5 就會出現；需要你動手時會跳通知提醒。
- 想知道每一種資料的詳細同步方式，請看[同步規則](docs/sync-rules.md)。

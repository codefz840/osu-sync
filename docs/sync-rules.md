# osu-sync 同步規則

這份是同步行為的完整說明（也是開發時的規格）。一般使用請看 [README](../README.md)。

## 使用
- Linux：`osu-sync`；Windows：`osu-sync.exe`。第一次開啟會用一頁一頁的導引帶你完成設定（固定大小的視窗，niri 等平舖式桌面會讓它浮動顯示）：
  1. 打招呼，可以選介面語言；2 秒後自動下一頁（正在選語言時，等選完再過 2 秒）。
  2. 確認 osu!stable 和 osu!lazer 的資料夾：遊戲正在執行時，直接用遊戲實際使用的資料夾（優先於預設位置的猜測）；找不到的話，把遊戲打開就會自動填入，也可以按「瀏覽…」自己選（自己選的不會被覆蓋）。兩邊都找到後按「下一步」。
  3. 計算第一次同步（顯示進度百分比）：左邊 stable、右邊 lazer，各列出會加進來的圖譜、成績、收藏夾和 skin 數量與檔案大小。兩邊在同一顆硬碟時用連結共用檔案，幾乎不佔空間；不在同一顆時，空間不夠（保留 1 GB）就不能開始。按「開始同步」才會執行（兩個遊戲都要先關閉）；有兩邊內容不同的 skin 時，會先讓你選每個要以哪邊為準。兩邊已經一樣的話直接跳到最後一頁。
  4. 同步進度與預估剩餘時間；按「在背景繼續」可以關掉視窗，同步照常進行。
  5. 結果：兩邊各實際加了多少。之後在背景自動同步。
  
  之後在「設定」改資料夾時，「狀態」頁會先列出這組資料夾第一次同步的數量，確認後才執行。同步時狀態列會顯示進度；一次新增 100 個圖譜以上時，會提醒完成前先不要開啟 osu，完成後再通知一次。
- 關閉視窗會縮到系統匣繼續在背景同步；從系統匣選「結束」才會退出。
- 預設登入時自動啟動（`--tray` 直接縮到系統匣），可在設定關閉。
- 介面語言：繁體中文、简体中文、English。預設跟著系統（台灣／香港／澳門的中文是繁體，其他中文是簡體，其他語言是英文；Linux 看 `LANG`），可在導引第一頁或「設定」→「一般」→「語言」切換，立即生效。

## 同步規則
- **lazer → stable**：圖譜以連結放進 `Songs`；stable 能表示的分數（mod 都是 stable 有的、無自訂參數）寫入 `scores.db`，重播改寫為 stable 格式放進 `Data/r`。
  stable 關閉時同步的圖會直接登記進 `osu!.db`（只新增工具的資料夾、移除工具刪掉的資料夾，其他項目原樣保留），stable 開啟就看得到，不用按 F5；stable 執行中同步的圖，會在它關閉後補登記。
  stable 已有同名資料夾、或 lazer 裡有兩個圖譜會用到同一個資料夾名稱（同一首匯入兩次）時，只放第一個，其他的跳過並在同步結果中說明。
- **stable → lazer**（lazer 關閉時）：用 lazer 本身的匯入程式寫入 `client.realm`。第一次同步時，兩邊已有的同線上 ID 不同版本會各自保留；之後在 stable 下載到 lazer 已有圖譜的新版本，會以 lazer 的「更新圖譜」方式取代 lazer 的舊版本（舊版本放進回收區），stable 裡工具放的舊版本資料夾也會跟著移除。
- **遊戲執行中下載的新圖**：以 `.osz` 交給執行中的另一個遊戲即時匯入，兩邊馬上看得到（stable 會等目前這首歌結束才匯入，不會打斷遊玩）。等 stable 關閉後，自動把兩邊重複的檔案換成連結。一次超過 20 個圖譜（例如第一次同步）不走這條路，改用一般方式；Linux 上送進 stable 需要 osu-winello。lazer 已有的圖譜在 stable 下載到新版本時，也一樣直接交給執行中的 lazer：馬上看得到，但 lazer 會把它當成另一個圖譜匯入，舊版本和它的成績留在原處（lazer 關閉時才下載的新版本，則用 lazer 的更新流程取代舊版本並保留成績）。
- **通知**：需要你動手時（stable 要按 F5、要重開 lazer）會跳出桌面通知。同步停止時（lazer 更新後資料庫版本變了、找不到資料夾、同步出錯）也會通知一次，系統匣圖示會加上紅色驚嘆號，恢復後自動消失。
- **收藏夾**：同名合併；移除只會移除工具加進去的項目。需兩個遊戲都關閉。
- **skin**（舊式 skin，也就是 stable 的 `Skins` 資料夾）：
  - stable 獨有的 skin 會加進 lazer；lazer 開著時直接交給它匯入，lazer 只會跳通知，不會換掉正在用的 skin。只在 lazer 才有的 skin（包括 Argon、Triangles 這類）不會送到 stable。
  - 兩邊都有的 skin 逐檔同步：哪邊改了就複製到另一邊；兩邊都改了同一個檔案，留比較新的那份。寫進 lazer 要等 lazer 關閉，寫進 stable 隨時都可以。
  - `skin.ini` 以 stable 為準（lazer 匯入時會用自己的格式重寫它，那份不會寫回 stable）；lazer 的版面檔（`.json`）只留在 lazer。
  - 一邊刪掉 skin，另一邊對應的 skin 也移到回收區。
  - 第一次配對時兩邊內容不同的 skin，會在「狀態」頁（或第一次使用的引導）列出來，由你一個一個選要以哪邊為準；選之前先不同步。
  - skin 檔案不用硬連結（只用 reflink 或複製），避免在一邊直接改檔時連另一邊一起改到。被換掉的檔案也放進回收區。
- **刪除**：只刪工具自己同步過去的東西，先放回收區（遊戲資料夾內的 `osu-sync-trash`）保留 7 天，可在 GUI 還原。
- 因為遊戲開著而還沒同步的圖譜、分數、收藏夾，「狀態」頁會列出各有多少，並說明要等哪個遊戲關閉，例如「等 lazer 和 stable 關閉後同步：分數 3 筆 · 收藏夾 1 個」。
- 寫入任一遊戲的資料庫前都會先備份（`osu-sync-trash/backup`，每個檔案保留最近 5 份）；該遊戲執行中時寫入會排隊等它關閉。

## 空間
reflink（btrfs/xfs）＞硬連結（同一分割區）＞複製，自動選擇。NTFS 上每個檔案最多建 1000 個連結（Windows 上限 1024），超過的小檔改用複製。
stable 的 `.osu` 也用硬連結；若 stable 編輯器原地改寫了工具連結過去的 `.osu`，下次同步會斷開連結並提示 lazer 那張圖需重新下載。
第一次同步完成後，「狀態」頁會詢問要不要掃描 stable 原有的圖譜和 skin：內容和 lazer 相同的檔案（不含 `.osu`）可換成連結以釋放空間，確認後才執行；之後可在「設定」重新掃描。skin 只在支援 reflink 的硬碟上才換（不用硬連結），在一邊直接改檔時兩邊會自動分開。
stable 的 skin 加進 lazer 時，也先用 reflink 放進 lazer 的檔案庫，不另外複製一份。

## 版本相容
內建的 lazer 程式庫（`ppy.osu.Game`）必須和你的 lazer 使用相同的資料庫結構版本，否則工具只讀不寫並在 GUI 提示。lazer 更新到新的結構版本後，需要把 `src/OsuSync.Core/OsuSync.Core.csproj` 的 `OsuVersion` 換成對應版本再重新建置。

## 建置
需要 .NET 10 SDK。
```
dotnet test osu-sync.slnx
dotnet publish src/OsuSync.App -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/linux-x64
```
`-r win-x64` 可在 Linux 上直接建置 Windows 版。`spike/` 是命令列同步測試工具：`dotnet run --project spike -- <lazer> <stable> <資料夾> [lazer執行中] [stable執行中]`。

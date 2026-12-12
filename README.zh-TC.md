# simplified_mpv

**Traditional Chinese (zh-TC)**  
本專案由人與 AI 協作完成. 部分 AI 生成內容可能尚未經人工逐項核對, 如有謬誤, 敬請見諒.

[English](README.md) | zh-TC | [zh-SC](README.zh-SC.md)

## 專案簡介

simplified_mpv 是 Windows x64 的便攜式 mpv 設定包. 提供中文介面, 介面文字採用 TC. 可播放本機影片、音樂、網路媒體及直播, 並提供獨立的播放清單視窗.

## 安裝和啟動

請使用裝有 .NET Framework 4.8 的 Windows x64. 解壓縮離線包後, 在解壓縮的資料夾內用 Windows PowerShell 執行下列指令.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Destination "$env:LOCALAPPDATA\simplified_mpv"
```

開啟目的資料夾的 `mpv.exe`. 安裝程式會核對隨附的依賴並離線安裝.

升級前先關閉 mpv, 再執行同一條指令. 安裝程式會更新自上次安裝後未變更的受管理檔案, 並保留改過的設定和使用者資料. 如果已修改的程式檔案發生衝突, 安裝程式會在寫入前停止.

如果自訂過 `portable_config/menu.conf`, 請從解壓後的 `payload/portable_config/menu.conf` 把資料夾載入、排序和隨機開始的新項目合併到自訂選單.

## 快速上手

| 要做的事 | 操作 |
| --- | --- |
| 開啟媒體 | 將檔案拖入播放器或按 `Ctrl+O`. 按 `Ctrl+Shift+O` 可追加至清單. 複製網路媒體或直播網址後, 按 `Ctrl+V` 開啟. |
| 控制播放 | 按 `Space` 播放或暫停. 方形停止鈕會保留清單. 左右方向鍵跳轉 0.5 秒, 加按 `Ctrl` 跳轉 5 秒. 滑鼠停在進度條上可預覽影片. 按 `L` 切換單檔循環. |
| 瀏覽檔案及排列清單 | 按 `F8` 開啟獨立視窗, 在檔案列表分頁瀏覽. 用 `Ctrl`、`Shift` 多選, 或用 `Ctrl+A` 全選. 在播放清單中拖曳選取列可調整順序. 點欄名排序, 再點一次反轉排序. 右鍵點檔案可開啟並複製 MediaInfo 報告. |
| 貼合播放清單 | 用貼合控制選擇左側或右側. 貼合後, 兩個視窗會一起移動. |
| 開單檔時載入資料夾 | 在 `開啟` 選單勾選 `開啟單檔時載入同資料夾媒體`, 從點選的檔案開始播放. `資料夾清單的預設排序` 預設檔名升序, 可改用檔名、曲目、時長或副檔名的升序或降序. 兩項設定會記憶. |
| 從隨機一項開始 | 在播放器的播放清單選單或清單視窗的右鍵選單選擇 `隨機開始`. 後續沿用目前的播放模式和清單順序. |
| 選擇字幕和歌詞 | 影片字幕依序優先選擇 TC、SC、英文. 同一類別優先使用同名外掛字幕. 音樂優先顯示內嵌同步歌詞, 其次為同名 LRC. 右鍵選單可手動切換. |
| 調整音量和續播設定 | 用上下方向鍵調音量, 加按 `Ctrl` 或 `Shift` 可放大步進. 重開播放器會沿用音量. 若需要記住進度及選軌, 可啟用續播選項. |
| 查閱快捷鍵 | 按 `F1` 查看常用快捷鍵及目前的步進設定. |

## 從源碼構建

將 [dependencies.json](dependencies.json) 和 [runtime-lock.json](runtime-lock.json) 所列的上游二進位封裝放入同一個依賴資料夾. 切換至對應版本的源碼, 在 Windows PowerShell 執行下列指令. 對應源碼請見 [第三方授權](THIRD-PARTY.md).

```powershell
.\Build.ps1 -OutputDirectory .\dist -DependencyCache .\dependencies -Revision v0.1.1
```

## 待辦

- 擴充 HDR 顯示、音訊輸出切換, 以及不同顯示縮放比例下的多螢幕貼合實測.
- 增加直播畫質切換及重新連線的測試案例.
- 使用相容光碟及 Java 執行環境測試 Blu-ray 互動式選單.

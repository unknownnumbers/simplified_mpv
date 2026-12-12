# simplified_mpv

**English (en)**  
This project was made by people working with AI. Some AI-generated material may still await item-by-item human review. Please excuse any errors.

**Traditional Chinese (zh-TC)**  
本專案由人與 AI 協作完成. 部分 AI 生成內容可能尚未經人工逐項核對, 如有謬誤, 敬請見諒.

**Simplified Chinese (zh-SC)**  
本项目由人与 AI 协作完成. 部分 AI 生成内容可能尚未由人工逐项核对, 如有谬误, 敬请见谅.

[English](#overview) | [zh-TC](README.zh-TC.md) | [zh-SC](README.zh-SC.md)

## Overview

simplified_mpv is a portable mpv setup for Windows x64. The interface language is Chinese, with labels written in TC. It plays local video and music, opens network media and live streams, and adds a separate playlist window.

## Install and start

Use Windows x64 with .NET Framework 4.8. Extract the offline package, then run the command below in Windows PowerShell from the extracted folder.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Destination "$env:LOCALAPPDATA\simplified_mpv"
```

Open `mpv.exe` in the destination folder. The setup verifies the bundled dependencies and installs them offline.

Close mpv before upgrading and run the same command. The installer updates managed files that still match their installed versions. It preserves edited settings and user state. A conflict with an edited program file stops the upgrade before writing.

For a customized `portable_config/menu.conf`, copy the new entries for folder loading, sorting, and random start from `payload/portable_config/menu.conf` in the extracted package into your menu.

## Quick start

| Task | Controls |
| --- | --- |
| Open media | Drop files on the player or use `Ctrl+O`. Use `Ctrl+Shift+O` to add files to the queue. Copy a media or live-stream URL and use `Ctrl+V` to open it. |
| Queue the folder when opening one file | In `開啟`, enable `開啟單檔時載入同資料夾媒體`. Playback starts at the chosen file. The default is filename ascending. Choose either direction for filename, title, duration, or extension under `資料夾清單的預設排序`. Both settings are remembered. |
| Control playback | Use `Space` to play or pause. The square stop button keeps the queue available. Use the left and right arrow keys to seek by 0.5 seconds, or add `Ctrl` for 5 seconds. Hover over the timeline for a video preview. Use `L` to toggle single-file looping. |
| Browse and arrange the queue | Use `F8` to open the separate window. Browse files in its file-list tab, and select multiple rows with `Ctrl`, `Shift`, or `Ctrl+A`. Drag queued rows to reorder them. Click a column heading to sort, and click it again to reverse the order. Right-click a file to open a copyable MediaInfo report. |
| Attach the playlist window | Use the attachment control and choose the left or right side. The attached windows move together. |
| Start from a random item | Choose `隨機開始` from the player's playlist menu or the queue's right-click menu. The existing playback mode and queue order still apply. |
| Select subtitles and lyrics | Automatic video subtitle selection prefers TC, then SC, then English. Same-name sidecar subtitles take priority within each group. Music prefers embedded timed lyrics, with same-name LRC as a fallback. The right-click menu offers manual selection. |
| Adjust sound and resume behavior | Use the up and down arrow keys for volume. Holding `Ctrl` or `Shift` sets a larger step. Volume carries across sessions. Playback position and track selection can be remembered by enabling the resume option. |
| See shortcuts | Use `F1` for the current controls and configured step sizes. |

## Build from source

Save the pinned upstream files from [dependencies.json](dependencies.json) and the binary archives from [runtime-lock.json](runtime-lock.json) in a dependency folder. Run this command from the source checkout with a new output folder. See [Source and licenses](THIRD-PARTY.md) for the corresponding sources.

```powershell
.\Build.ps1 -OutputDirectory .\dist -DependencyCache .\dependencies -Revision v0.1.1
```

## To do

- Extend real-device testing for HDR displays, audio-output switching, and multi-monitor docking at different display scales.
- Expand coverage of live-stream quality changes and reconnect behavior.
- Test Java-based Blu-ray menus with compatible discs and a Java runtime.

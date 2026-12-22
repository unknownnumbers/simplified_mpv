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

If you customized `portable_config/input.conf`, `menu.conf`, or `mpv.conf`, merge the new shortcuts, menu entries, or player options from the corresponding files under `payload/portable_config` in the extracted package.

## Quick start

| Task | Controls |
| --- | --- |
| Open media | Drop files on the player or use `Ctrl+O`. Use `加入檔案` in the playlist menu to add files to the queue. Copy a media or live-stream URL and use `Ctrl+V` to open it. |
| Queue the folder when opening one file | In `開啟`, enable `開啟單檔時載入同資料夾媒體`, or use `開啟單檔的設定` in the playlist right-click menu. Playback starts at the chosen file. Choose either direction for filename, title, duration, or extension. The default is filename ascending. The shared settings are remembered across restarts. |
| Control playback | Use `Space` to play or pause. The square stop button keeps the queue available. Use the left and right arrow keys to seek by 0.5 seconds, or add `Ctrl` for 5 seconds. Hover over the timeline for a video preview. Use `L` to cycle no repeat, repeat track, and repeat queue. `R` toggles shuffle, `Q` starts at a random item, and `E` stops. |
| Check playback status | The window caption shows the playing, paused, or stopped state before the audio track title. The current playlist item's marker is blue while playing and red while paused or stopped. |
| Browse and arrange the queue | `H` toggles the separate playlist window. The number column shows each item's position in the full queue while filtering. Browse files in the file-list tab, and select multiple rows with `Ctrl`, `Shift`, or `Ctrl+A`. Drag queued rows to reorder them. Click a sortable column heading to change the order. Right-click a file to open a copyable MediaInfo report. |
| Locate and control playback | The playlist opens at the active item. Use `目前曲目` while browsing to locate it. This clears the search if the item is hidden. `Space` plays or pauses when the playlist has focus. |
| Use file and playlist shortcuts | Right-click in the file list to append selected files. From the playlist, locate the current item or remove duplicate paths and URLs while keeping the playing item. Use `Ctrl+Z` to undo duplicate cleanup. |
| Undo and redo queue edits | `Ctrl+Z` undoes and `Ctrl+Y` redoes up to 100 edits in the current queue. A new edit clears the redo history. If an added item is already playing, undo keeps it in the queue so playback continues. |
| Attach the playlist window | Choose a side in the attachment menu, or hold `Ctrl` and drag the title bar to snap onto any of the player's four edges. Drag an attached title bar normally to move both windows. Resize from the exposed edges. The panel remembers its side, position, and size, and shares the player's taskbar group. |
| Use the playlist in fullscreen | An attached panel hides as the player goes fullscreen and returns to its prior position on exit. `H` can bring it up over the video. A panel you close stays closed. |
| Start from a random item | Choose `隨機開始` from the player's playlist menu or the queue's right-click menu. An open playlist scrolls to the chosen item. The existing playback mode and queue order still apply. |
| Select subtitles and lyrics | Automatic video subtitle selection prefers TC, then SC, then English. Same-name sidecar subtitles take priority within each group. Music prefers embedded timed lyrics, with same-name LRC as a fallback. The right-click menu offers manual selection. |
| Adjust sound and resume behavior | Use the up and down arrow keys for volume. Holding `Ctrl` or `Shift` sets a larger step. Volume carries across sessions. Playback position and track selection can be remembered by enabling the resume option. |
| Lock the window aspect ratio | In a normal window, right-click and select `畫面` > `鎖定目前視窗比例`. Drag any edge or corner to scale the window at its current ratio, even when playing music. Clear the check mark to adjust width and height independently. Each new window starts unlocked. |
| Use letter shortcuts | The player accepts upper- and lowercase letters. Press `Q` or `q` to start at a random item, and `R` or `r` to toggle shuffle. This also applies to the four Ctrl shortcuts. Use `Ctrl+O` to open files and `加入檔案` on the playlist menu to append them. |
| Adjust and remember speed | `A` and `D` adjust playback speed by a configurable step, 0.1× by default. `S` switches between 1× and the last non-normal speed. Global speed memory is on by default and can be changed in the speed menu. |
| View live playback information | `I` toggles a separate window with playback, video, audio, and performance tabs. The performance tab includes per-pass rendering times when the renderer reports them, plus graphs of buffer lead, read rate, and forward cache. Copy selected rows with `Ctrl+C`. Use `T` in the player or information window to toggle always-on-top for the focused window. Use `播放資訊顯示方式` in the right-click menu to choose the in-player display. |
| Reopen the information window | The window restores its position, size, selected tab and performance page, and its own `T` setting across player restarts. |
| See shortcuts | Use `F1` to toggle the shortcut guide and view the configured step sizes. |

## Build from source

Building the window extension requires x64 MinGW-w64 GCC (`gcc.exe`) on `PATH`. The player runs without a compiler.

Save the pinned upstream files from [dependencies.json](dependencies.json) and the binary archives from [runtime-lock.json](runtime-lock.json) in a dependency folder. Run this command from the source checkout with a new output folder. See [Source and licenses](THIRD-PARTY.md) for the corresponding sources.

```powershell
.\Build.ps1 -OutputDirectory .\dist -DependencyCache .\dependencies -Revision v0.1.3
```

## To do

- Extend real-device testing for HDR displays, audio-output switching, and multi-monitor docking at different display scales.
- Expand coverage of live-stream quality changes and reconnect behavior.
- Test Java-based Blu-ray menus with compatible discs and a Java runtime.

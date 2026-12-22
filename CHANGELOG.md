# v0.1.3

- Added a window aspect ratio lock under `畫面` > `鎖定目前視窗比例`. It starts off in each window. Enable it to preserve the current playback area ratio while dragging any edge or corner, including during audio playback. The video keeps its original proportions.
- Added uppercase aliases for ten letter shortcuts and four Ctrl shortcuts in the player. The playlist and playback information windows also accept shifted letter shortcuts outside text fields. Existing Shift+arrow controls are unchanged.

# v0.1.2

- Grouped the playlist and player in the Windows taskbar. The playlist restores its attached side, position, and size, supports four-sided attachment and Ctrl-drag snapping, and can be resized while attached.
- Added a configurable playlist number column that keeps the full queue position when filtered.
- Added current-track navigation, playback control from the playlist, fullscreen hide and summon, and multi-step undo and redo for queue edits.
- After removing selected playlist entries, select the next surviving row, or the preceding row at the end of the list.
- Use H for the playlist, I for live playback information, and L to switch among three loop modes. E stops playback, R toggles shuffle, and Q starts at a random item.
- Display the matching shortcut beside context menu actions and place live playback information and its display setting near the top of the menu.
- Expanded the live playback information window with playback, video, audio, and performance tabs and copyable live values.
- Added per-pass rendering times and buffer graphs to the performance tab, and T to toggle always-on-top in the focused player or information window.
- Remember the information window's position, size, selected tab and performance page, and its own always-on-top setting.
- Added configurable speed steps and global speed memory, with S to switch between normal and the last non-normal speed.
- Added persistent play, pause, and stop status to the native window caption for audio files.
- The current playlist marker turns red when playback is paused or stopped.
- Added folder-loading preferences, file-list append, and undoable duplicate cleanup to the playlist window menus. Random start locates the chosen item in an open playlist.

# v0.1.1

- Added a remembered option to queue a local file's folder, sorted by filename, title, duration, or extension, and start at the chosen file.
- Added a one-shot random playlist start that retains the active playback mode and queue order.

# v0.1.0

- Added a portable Windows x64 configuration with Chinese menus in TC, video previews, playback controls, and global volume persistence.
- Added a separate playlist window with manual docking, multi-selection, drag reorder, column sorting, and MediaInfo reports.
- Added language-prioritized video subtitles and synchronized music lyrics with selectable embedded and sidecar sources.
- Added an offline installer with upgrade handling for local settings and playback state.

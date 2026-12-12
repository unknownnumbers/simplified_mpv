# simplified_mpv

**Simplified Chinese (zh-SC)**  
本项目由人与 AI 协作完成. 部分 AI 生成内容可能尚未由人工逐项核对, 如有谬误, 敬请见谅.

[English](README.md) | [zh-TC](README.zh-TC.md) | zh-SC

## 项目简介

simplified_mpv 是 Windows x64 的便携式 mpv 配置包. 提供中文界面, 界面文字采用 TC. 可播放本地视频、音乐、网络媒体和直播, 并提供独立的播放列表窗口.

## 安装和启动

请使用装有 .NET Framework 4.8 的 Windows x64. 解压离线包后, 在解压后的文件夹中用 Windows PowerShell 运行以下命令.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Destination "$env:LOCALAPPDATA\simplified_mpv"
```

打开目标文件夹中的 `mpv.exe`. 安装程序会核对随附的依赖并离线安装.

升级前先关闭 mpv, 再运行同一条命令. 安装程序会更新自上次安装后未更改的受管文件, 并保留改过的设置和用户数据. 如果已修改的程序文件发生冲突, 安装程序会在写入前停止.

如果自定义过 `portable_config/menu.conf`, 请从解压后的 `payload/portable_config/menu.conf` 把文件夹载入、排序和随机开始的新项目合并到自定义菜单.

## 快速上手

| 要做的事 | 操作 |
| --- | --- |
| 打开媒体 | 将文件拖入播放器或按 `Ctrl+O`. 按 `Ctrl+Shift+O` 可追加到列表. 复制网络媒体或直播网址后, 按 `Ctrl+V` 打开. |
| 控制播放 | 按 `Space` 播放或暂停. 方形停止按钮会保留列表. 左右方向键跳转 0.5 秒, 加按 `Ctrl` 跳转 5 秒. 鼠标停在进度条上可预览视频. 按 `L` 切换单文件循环. |
| 浏览文件和排列列表 | 按 `F8` 打开独立窗口, 在文件列表标签页浏览. 用 `Ctrl`、`Shift` 多选, 或用 `Ctrl+A` 全选. 在播放列表中拖动选中的行可调整顺序. 点击列名排序, 再点击一次反转顺序. 右键点击文件可打开并复制 MediaInfo 报告. |
| 贴合播放列表 | 用贴合控件选择左侧或右侧. 贴合后, 两个窗口会一起移动. |
| 打开单个文件时载入文件夹 | 在 `開啟` 菜单勾选 `開啟單檔時載入同資料夾媒體`, 从所选文件开始播放. `資料夾清單的預設排序` 默认为文件名升序, 可按文件名、曲目、时长或扩展名升序或降序. 两项设置都会记忆. |
| 从随机一项开始 | 在播放器的播放列表菜单或列表窗口的右键菜单选择 `隨機開始`. 后续沿用当前的播放模式和列表顺序. |
| 选择字幕和歌词 | 视频字幕依次优先选择 TC、SC、英文. 同一类别优先使用同名外挂字幕. 音乐优先显示内嵌同步歌词, 其次为同名 LRC. 右键菜单可手动切换. |
| 调节音量和续播设置 | 用上下方向键调节音量, 加按 `Ctrl` 或 `Shift` 可加大步进. 重开播放器会沿用音量. 如需记住进度和选轨, 可启用续播选项. |
| 查看快捷键 | 按 `F1` 查看常用快捷键及当前的步进设置. |

## 从源码构建

将 [dependencies.json](dependencies.json) 和 [runtime-lock.json](runtime-lock.json) 所列的上游二进制包放入同一个依赖文件夹. 切换至对应版本的源码, 在 Windows PowerShell 运行以下命令. 对应源码请见 [第三方授权](THIRD-PARTY.md).

```powershell
.\Build.ps1 -OutputDirectory .\dist -DependencyCache .\dependencies -Revision v0.1.1
```

## 待办

- 扩展 HDR 显示、音频输出切换和不同显示缩放比例下的多屏贴合实测.
- 增加直播画质切换和重新连接的测试用例.
- 使用兼容光盘及 Java 运行环境测试 Blu-ray 交互式菜单.

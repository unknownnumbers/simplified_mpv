# Source and licenses

The original simplified_mpv code and configuration are licensed under
[GPL-3.0-only](licenses/GPL-3.0-only.txt). The original README files and changelog
are licensed under [CC BY-SA 4.0](licenses/CC-BY-SA-4.0.txt).

| Component | Source and license |
| --- | --- |
| mpv 0.42.0-2 (MSYS2 UCRT64) | [MSYS2 binary, corresponding source archive, and packaging metadata](https://packages.msys2.org/packages/mingw-w64-ucrt-x86_64-mpv). The [runtime lock](runtime-lock.json) lists exact binaries and files. The [source lock](source-lock.json) provides corresponding source URLs, SHA-256 digests, and build recipe verification. Original notices from the binary packages are in the installed `licenses/` folder. Additional upstream notices are in [licenses/msys2-source](licenses/msys2-source) and indexed in the [source notice lock](source-notice-lock.json). |
| uosc 5.13.0 | [Upstream source and build files](https://github.com/tomasklaen/uosc/tree/d124c2c930d69446448022851373e00ae592390d). Modified files in `payload/portable_config/scripts/uosc`, including the `zh-HK.json` menu translation, retain the [upstream LGPL terms](licenses/uosc-LICENSE.LGPL). Its Material Icons Round font is [licensed under Apache 2.0](licenses/Material-Icons-LICENSE.txt). |
| thumbfast | [Upstream source at 3b02f84](https://github.com/po5/thumbfast/tree/3b02f84d6f1fd2fd94110357e06b989883420a8c). The installed script and its [MPL 2.0 license](payload/portable_config/licenses/thumbfast.txt) are unchanged. uosc's utility file also contains an upstream notice for code from thumbfast. |
| MediaInfoLib 25.10 | [MediaInfoLib source](https://github.com/MediaArea/MediaInfoLib/tree/v25.10) and [license](https://mediaarea.net/en/MediaInfo/License). The upstream binary archive includes the library's license. |
| yt-dlp 2026.12.06 | [Upstream release and source](https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.06), [Windows build and pinned requirements](https://github.com/yt-dlp/yt-dlp/tree/8e2116f51251506f0f041f089695a375b528ed4b/bundle), [Python 3.14.10 source](https://www.python.org/downloads/release/python-31410/), [original license](licenses/yt-dlp-LICENSE.txt), and [upstream third-party notices](licenses/yt-dlp-THIRD_PARTY_LICENSES.txt). |
| QuickJS-NG 0.14.0 | [Upstream release and source](https://github.com/quickjs-ng/quickjs/releases/tag/v0.14.0) and [original license](licenses/QuickJS-NG-LICENSE.txt). |

The dependency hashes and original download URLs are in [dependencies.json](dependencies.json).

## Window extension build

The project builds `WindowRatio.dll` from [WindowRatio.c](src/WindowRatio.c) with [MinGW-w64 GCC](https://www.mingw-w64.org/). The v0.1.3 Windows package was built using [WinLibs GCC 16.2.0, MinGW-w64 14.0.0 UCRT, revision 3](https://github.com/brechtsanders/winlibs_mingw/releases/tag/16.2.0posix-23.1.3-14.0.0-ucrt-r3). The extension imports only Windows system libraries and uses the player's existing Lua 5.1 runtime. The compiler is a build tool and is excluded from the download.

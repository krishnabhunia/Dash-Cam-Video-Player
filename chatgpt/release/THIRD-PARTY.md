# Media tools and Windows dependencies

The Windows bundle includes independent FFmpeg and FFprobe programs that communicate with the player through files and operating-system pipes. These tools are built with GPL-licensed libx264. The package includes their corresponding source archives, compiler configuration and license texts under `tools/corresponding-source/`. The binaries use the FFmpeg project's GPL version 2 or later configuration. The matching sources for FFmpeg 9.0.2, x264 and zlib are pinned by Git revision and SHA-256 in `build_media.py`.

The build uses w64devkit 2.6.0 for Windows x64 and NASM 2.16.03. Its MinGW runtime notices accompany the tools. The Windows player also ships the Microsoft .NET Windows Desktop runtime and WebView2 SDK assemblies. The WebView2 Evergreen runtime is installed separately by Microsoft's signed bootstrapper when needed. The Microsoft notices for the shipped SDK and framework packages are copied from NuGet into the package.

- [FFmpeg](https://github.com/FFmpeg/FFmpeg/tree/946fcce07b6dcd0331c8cc609192aeff5e1924f8)
- [x264](https://github.com/mirror/x264/tree/31e19f92f00c7003fa115047ce50978bc98c3a0d)
- [zlib](https://github.com/madler/zlib/tree/51b7f2abdade71cd9bb0e7a373ef2610ec6f9daf)
- [w64devkit](https://github.com/skeeto/w64devkit/releases/tag/v2.6.0)
- [Microsoft WebView2 distribution](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution)

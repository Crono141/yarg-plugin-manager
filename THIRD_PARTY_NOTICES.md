# Third-party notices

## YargNetplay

<https://github.com/Johnnycyan/YargNetplay>, MIT license.

The way the manager keeps plugins installed comes from YargNetplay's installers (`installer/install.sh` and `installer/install.ps1`), by way of the YARG Song Browser's installers that were adapted from them: finding YARC Launcher installs, the pinned and checksum-verified BepInEx download, and the auto-reinstall (watching the launcher's install folders, waiting until it has stopped writing for 10 seconds, a check every 30 minutes). Used in `src/Core/YargInstalls.cs`, `src/Core/BepInExSetup.cs` and `src/Core/Watcher.cs`; no code was copied verbatim (it's a C# port of shell and PowerShell scripts).

```
MIT License

Copyright (c) 2026 Johnnycyan

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Shipped in the published executables

- **.NET 8 runtime** (<https://github.com/dotnet/runtime>), MIT license, Copyright (c) .NET Foundation and Contributors: the published builds are self-contained.
- **Avalonia 11.3** (<https://github.com/AvaloniaUI/Avalonia>), MIT license, Copyright (c) AvaloniaUI OÜ: the window.
- **SkiaSharp and HarfBuzzSharp** (<https://github.com/mono/SkiaSharp>), MIT license, Copyright (c) 2015-2016 Xamarin, Inc., Copyright (c) 2017-2018 Microsoft Corporation: Avalonia's drawing.
- **Inter** font (<https://github.com/rsms/inter>), SIL Open Font License 1.1, Copyright (c) 2016 The Inter Project Authors: the window's text.

## Downloaded when needed (not shipped)

- **BepInEx 5.4.23.6** (<https://github.com/BepInEx/BepInEx>), LGPL-2.1: downloaded from its GitHub releases into the YARG folder, checked against its published SHA-256.

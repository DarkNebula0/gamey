# Third-party notices

Gamey itself is under the MIT license ([LICENSE](LICENSE)). This page is about what is not Gamey's own.

## In this repository

- **Patches for Wine** (`recipes/patches/`, their `license:` line says it): changes to Wine's source, under Wine's license, the GNU
  LGPL 2.1 or later ([licenses/LGPL-2.1.txt](licenses/LGPL-2.1.txt)). Where one comes from somebody else's work, its header names it
  (Nokcandu, vakesz/TrackMania-MacOS, Endfield_FineWine).
- **Patches for AnimeStudio** (`scripts/shader-extract/*.patch`): under AnimeStudio's MIT license, below.

## Downloaded by Gamey, not part of it

Recipes name addresses and checksums; Gamey downloads the files from their makers onto your Mac, and builds Wine there. They keep
their own licenses: Wine (LGPL), FEX, mtld3d, SDL and the other libraries an engine lists, Apple's Game Porting Toolkit (Apple's
license, which you accept at Apple), Steam, launchers and games.

## Inside Gamey.app

The full license texts are in `Gamey.app/Contents/Resources/Licenses`; `scripts/collect-licenses.py` puts them there and stops the
build when it doesn't know one.

| What | License |
|---|---|
| .NET runtime and libraries, CommunityToolkit.Mvvm (.NET Foundation, Microsoft) | MIT |
| Avalonia (AvaloniaUI OÜ), MicroCom (Nikita Tsukanov), Tmds.DBus (Tom Deseyn and others) | MIT |
| SkiaSharp, HarfBuzzSharp (Microsoft) with Skia (Google, BSD 3-Clause), HarfBuzz and what those contain | MIT and others, see their notices |
| YamlDotNet (Antoine Aubry and contributors) | MIT |

The shader extractor (`Contents/Resources/tools/shader-extract`), which the shader warm-up uses to read the shader programs out of a
game's own data files on your Mac. It only reads the game's files; what it reads is kept on your Mac and is never uploaded or shared.

| What | License |
|---|---|
| AnimeStudio (text below) | MIT |
| in it: CSspv (Matthäus G. Chajdas) | BSD 2-Clause |
| in it: Brotli decoder (Google) | MIT |
| ImageSharp, ImageSharp.Drawing, Fonts (Six Labors), used in open source software | Apache 2.0 |
| SQLitePCLRaw (SourceGear) with SQLite (public domain), SPIRV-Cross (Khronos Group and others) | Apache 2.0 |
| Silk.NET (.NET Foundation) | MIT |
| MessagePack, Mono.Cecil, Newtonsoft.Json, SharpGen, Vortice, ZstdSharp, K4os.Hash.xxHash, Texture2DDecoder, System.CommandLine, Microsoft.Data.Sqlite | MIT |

## AnimeStudio

Built from https://github.com/Variante/AnimeStudio (branch `endfield`, commit a14566c4) by `scripts/shader-extract/build.sh`, with
these changes: it is built for plain .NET 9 instead of Windows (macos.patch), it knows Petit Planet (petitplanet-pr147.patch), and its
Windows libraries and its audio and script export and its list of keys for other games are left out, so nothing of FMOD, Unity, Autodesk's FBX or CUETools is in it. Its license:

    MIT License
    
    Copyright (c) 2016 Radu
    Copyright (c) 2016-2020 Perfare
    Copyright (c) 2022-2024 Razmoth
    Copyright (c) 2024-2025 Escartem
    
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

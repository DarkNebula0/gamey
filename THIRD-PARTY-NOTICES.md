# Third-party notices

Gamey.app carries the following software that is not part of Gamey itself.

## AnimeStudio (shader extractor)

Used by the shader warm-up to read the shader programs out of a game's own data files on your Mac. It is built from
https://github.com/Variante/AnimeStudio (branch `endfield`, commit a14566c4) with one change, scripts/shader-extract/macos.patch
(build for plain .NET 9 instead of Windows), and is placed in `Contents/Resources/tools/shader-extract`. It only reads the
game's files; what it reads is kept on your Mac and is never uploaded or shared. Its license:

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

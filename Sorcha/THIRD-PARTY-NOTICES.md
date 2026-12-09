# Third-party notices

Sorcha itself is licensed under the GNU Affero General Public License, version 3 (`LICENSE`). Its package also
includes the libraries below. Each keeps its own license. `tools\New-SorchaRelease.ps1` refuses to
package a library that is not listed here.

| File | Project | License |
| --- | --- | --- |
| `Brio.API.dll` | [Etheirys/Brio.API](https://github.com/Etheirys/Brio.API) | MIT |
| `Glamourer.Api.dll` | [Ottermandias/Glamourer.Api](https://github.com/Ottermandias/Glamourer.Api) | MIT |
| `Penumbra.Api.dll` | [Ottermandias/Penumbra.Api](https://github.com/Ottermandias/Penumbra.Api) | MIT |
| `Luna.dll` | [Ottermandias/Luna](https://github.com/Ottermandias/Luna) | AGPL-3.0 |
| `SharpCompress.dll` | [adamhathcock/sharpcompress](https://github.com/adamhathcock/sharpcompress) | MIT |
| `Microsoft.Extensions.DependencyInjection.dll`, `Microsoft.Extensions.DependencyInjection.Abstractions.dll`, `Microsoft.Extensions.Logging.Abstractions.dll`, `System.IO.Hashing.dll` | [dotnet/runtime](https://github.com/dotnet/runtime) | MIT |
| `Microsoft.Web.WebView2.Core.dll`, `WebView2Loader.dll` | [Microsoft.Web.WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) | BSD-3-Clause (below) |

## Luna

Luna is the shared library of Penumbra and Glamourer; their API libraries need it at runtime. Sorcha ships Luna
unmodified, as Penumbra builds it. Its source is at https://github.com/Ottermandias/Luna: the commit is the part after
`+` in `Luna.dll`'s product version (file properties, Details). Luna is licensed under the GNU Affero General Public
License, version 3, the same license as Sorcha (`LICENSE`).

## Microsoft Edge WebView2 SDK

Sorcha loads XIV Mod Archive's pages and downloads through the Microsoft Edge WebView2 Runtime that ships with
Windows; the package holds only the SDK files listed above, unmodified, under these terms:

```text
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## MIT licenses

Each MIT-licensed library above is provided under the following terms, with its copyright line:

- Brio.API: Copyright (c) 2025 Etheirys
- Glamourer.Api: Copyright (c) 2025 Ottermandias
- Penumbra.Api: Copyright (c) 2025 Ottermandias
- SharpCompress: Copyright (c) 2014 Adam Hathcock
- Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.DependencyInjection.Abstractions,
  Microsoft.Extensions.Logging.Abstractions and System.IO.Hashing: Copyright (c) .NET Foundation and Contributors

```text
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

# Third-party notices

KiSa Hotspot is distributed under the MIT License (see `LICENSE`). The following third-party
components are used by the application or included in this repository. They remain under their
own licenses.

## Windows Packet Filter (WinpkFilter)

- Vendor: NT Kernel Resources
- NT Kernel website: <https://www.ntkernel.com/>
- Product page: <https://www.ntkernel.com/windows-packet-filter/>
- Licensing: <https://ntkernel.com/windows-packet-filter/licensing>

The WinpkFilter kernel driver (`ndisrd.sys`, service `ndisrd`) is **not** included in this
repository or in release packages. **For a typical simple network setup with a single IPv4 address
on the upstream adapter, WinpkFilter is not required.** When the upstream adapter has more than one
IPv4 address, **installing the third-party WinpkFilter driver is required**: the user installs it
separately from NT Kernel and accepts the NT Kernel license terms. NT Kernel's free license is
intended for personal, non-commercial use and evaluation; commercial use or redistribution of the
driver requires a license from NT Kernel.

## NDISAPI / NDISAPI.NET

- Project: <https://github.com/wiresock/ndisapi>
- License: MIT
- Copyright (c) 2018 Vadim Smirnov

Included in this repository:

- `src/KiSa.Hotspot.Core/ThirdParty/NdisApiDotNet/` — C# wrapper sources (`ndisapi.net`),
  license text in `src/KiSa.Hotspot.Core/ThirdParty/NdisApiDotNet/LICENSE`;
- `src/KiSa.Hotspot.Core/ThirdParty/ndisapi/x64/ndisapi.dll` — prebuilt x64 user-mode library from
  the official NDISAPI binary package v3.6.1, license text in
  `src/KiSa.Hotspot.Core/ThirdParty/ndisapi/x64/LICENSE`.

```
MIT License

Copyright (c) 2018 Vadim Smirnov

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

## Microsoft .NET and Microsoft.Extensions

- Copyright (c) .NET Foundation and Contributors
- License: MIT
- Projects: <https://github.com/dotnet/runtime>, <https://github.com/dotnet/extensions>

The self-contained release packages include the .NET runtime and the following packages referenced
by the Windows service: `Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Hosting.WindowsServices`
and their transitive `Microsoft.Extensions.*` dependencies.

```
MIT License

Copyright (c) .NET Foundation and Contributors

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

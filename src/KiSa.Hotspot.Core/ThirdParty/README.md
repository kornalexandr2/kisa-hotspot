# Third-party components

This folder contains user-mode components of the open-source NDISAPI SDK, licensed under MIT:

- `NdisApiDotNet/` — C# wrapper sources from `wiresock/ndisapi` (`ndisapi.net`), MIT,
  see `NdisApiDotNet/LICENSE`.
- `ndisapi/x64/ndisapi.dll` — prebuilt x64 client library from the official NDISAPI binary
  package v3.6.1, MIT, see `ndisapi/x64/LICENSE` (original header in the upstream repository:
  Copyright (c) 2018 Vadim Smirnov).

These files are user-mode components only. The Windows Packet Filter kernel driver
(`ndisrd.sys`, WinpkFilter by NT Kernel) is **not** included in this repository or in release
packages. For a typical simple network setup with a single IPv4 address on the upstream adapter,
WinpkFilter is **not required**. When the upstream adapter has more than one IPv4 address,
**installing the third-party WinpkFilter driver is required**: the user installs it separately from
NT Kernel (<https://www.ntkernel.com/windows-packet-filter/>, <https://www.ntkernel.com/>) and
accepts the NT Kernel license terms (<https://ntkernel.com/windows-packet-filter/licensing>).

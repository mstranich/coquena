## Install

| Platform | Asset | Notes |
|---|---|---|
| Windows x64 | `coquena-<version>-win-x64.zip` | Or with Scoop: `scoop bucket add coquena https://github.com/mstranich/coquena` and `scoop install coquena` |
| Linux x64 | `coquena-<version>-linux-x64.tar.gz` | Tested on CachyOS with an AMD GPU |
| Linux arm64 | `coquena-<version>-linux-arm64.tar.gz` | Smoke-tested in CI only |
| macOS Apple Silicon (basic support) | `coquena-<version>-osx-arm64.tar.gz` | Unsigned: run `xattr -d com.apple.quarantine coquena` once after extracting |
| macOS Intel (basic support) | `coquena-<version>-osx-x64.tar.gz` | Unsigned: same as above. llama.cpp no longer publishes builds for Intel Macs: set the backend to `version: b13171` and `publish-to: self` in your recipe |
| Any, with .NET 10 | `coquena-<version>-portable.zip` | Run `dotnet coquena.dll` |

Every native build starts a supervised service and answers a chat prompt in CI before
it is published. Linux is tested on CachyOS with an AMD GPU; macOS on an Intel virtual
machine and on Apple Silicon in CI. Reports from other distributions, GPUs and real
Macs are welcome.

The native builds do not need .NET. `SHA256SUMS` lists the checksum of every asset.

Coquena checks GitHub once a day for a newer release and only shows a notice; turn it off with
`coquena config update-check set off` or `COQUENA_NO_UPDATE_CHECK=1`.

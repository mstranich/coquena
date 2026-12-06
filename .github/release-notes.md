## Install

| Platform | Asset | Notes |
|---|---|---|
| Windows x64 | `coquena-<version>-win-x64.zip` | Or with Scoop: `scoop bucket add coquena https://github.com/mstranich/coquena` and `scoop install coquena` |
| Linux x64 (experimental) | `coquena-<version>-linux-x64.tar.gz` | |
| macOS Apple Silicon (experimental) | `coquena-<version>-osx-arm64.tar.gz` | Unsigned: run `xattr -d com.apple.quarantine coquena` once after extracting. Installs and verifies the official Metal backend; starting servers is not available yet |
| Any, with .NET 10 | `coquena-<version>-portable.zip` | Run `dotnet coquena.dll` |

Coquena is developed and tested on Windows. The Linux and macOS builds are experimental:
they compile and start, but several features still depend on Windows. Reports are welcome.

The native builds do not need .NET. `SHA256SUMS` lists the checksum of every asset.

Coquena checks GitHub once a day for a newer release and only shows a notice; turn it off with
`coquena config update-check set off` or `COQUENA_NO_UPDATE_CHECK=1`.

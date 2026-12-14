# MapPackConverter

Desktop tool for converting ECU map packs between ASAM A2L, WinOLS KP, and TunerPro XDF on Windows, macOS, and Linux.

## Download

Download the latest binaries from [Releases](https://github.com/RazAlonn/MapPackConverter/releases) (no .NET runtime needed):

- **Windows (x64):** `MapPackConverter.exe`
- **macOS (Apple Silicon):** `MapPackConverter-osx-arm64.zip`
- **Linux (x64):** `MapPackConverter-linux-x64.tar.gz`

> **Unsigned binary note:** Release builds aren't code-signed. On Windows, click **More info -> Run anyway** if SmartScreen prompts; on macOS, right-click `MapPackConverter.app` -> **Open** (or run `xattr -dr com.apple.quarantine MapPackConverter.app`). You can also build from source below.

## Supported conversions

- **A2L -> XDF**
- **A2L -> KP**
- **KP -> XDF**
- **XDF -> KP**

## Notes

- Drag and drop map packs (and matching `.bin` files) directly onto the window
- Handles little-endian and big-endian layouts, multi-segment flash, integers, and IEEE-754 floats
- Verifies every written `.kp` file by reading it back before saving
- Shows skipped maps and conversion notes in the UI, with optional JSON report export
- A matching `.bin` file is only needed when converting from `.a2l`, an `.xdf` without a region size, or a `.kp` with cumulative axes

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build MapPackConverter.slnx -c Release
dotnet test MapPackConverter.slnx -c Release
dotnet run --project src/MapPackConverter.App -c Release
```

## Layout

- `src/MapPackCore/` - parsers, writers, and conversion logic
- `src/MapPackConverter.App/` - cross-platform Avalonia desktop UI
- `tests/MapPackCore.Tests/` - core unit and round-trip tests
- `tests/MapPackConverter.App.Tests/` - UI rules and state tests

## License

MIT. See [LICENSE](LICENSE).

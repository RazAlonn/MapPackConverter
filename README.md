# MapPackConverter

Windows desktop tool for converting ECU map packs between ASAM A2L, WinOLS KP, and TunerPro XDF.

![MapPackConverter](docs/preview.png)

## Download

Download the standalone `MapPackConverter.exe` from [Releases](https://github.com/RazAlonn/MapPackConverter/releases) (Windows 10/11 x64, no .NET runtime needed).

> **SmartScreen note:** The release binary isn't code-signed, so Windows may show a SmartScreen warning on first launch (**More info -> Run anyway**). You can check the SHA-256 hash on the release page or build from source below.

## Supported conversions

- **A2L -> XDF**
- **A2L -> KP** (WinOLS format 292)
- **KP -> XDF** (reads WinOLS KP formats 1..834)
- **XDF -> KP** (WinOLS format 292)

## Notes

- Drag and drop map packs (and optional `.bin` files) directly onto the window
- Handles little-endian and big-endian layouts, multi-segment flash, integers, and IEEE-754 floats
- Verifies every written `.kp` file by reading it back before saving
- Shows skipped maps and conversion notes in the UI, with optional JSON report export
- A matching `.bin` file is only needed when converting from `.a2l`, an `.xdf` without a region size, or a `.kp` with cumulative axes

## Building from source

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/MapPackConverter.App -c Release
```

## Layout

- `src/MapPackCore/` - parsers, writers, and conversion logic
- `src/MapPackConverter.App/` - WPF desktop UI
- `tests/MapPackCore.Tests/` - unit and round-trip tests

## License

MIT. See [LICENSE](LICENSE).

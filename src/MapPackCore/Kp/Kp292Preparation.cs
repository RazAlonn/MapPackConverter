namespace MapPackCore.Kp;

internal sealed record Kp292FolderEntry(uint Id, uint BuiltIn, string Name);

internal sealed record Kp292PreparedMap(
    MapEntry Map,
    uint FolderId,
    string KpName,
    string KpId,
    string KpComment,
    string WrittenName,
    string WrittenId,
    string WrittenComment,
    int WrittenRadix,
    string? WrittenFolder,
    string WrittenUnit,
    string Label);

internal sealed record Kp292PreparedPack(
    List<Kp292PreparedMap> Kept,
    List<SkippedItem> Skipped,
    List<Kp292FolderEntry> Folders,
    int ReplacedFolderChars);

/// <summary>Validates maps, resolves KP naming rules, and assigns deterministic folder IDs for format 292.</summary>
internal static class Kp292Preparation
{
    private const uint BuiltInMyMaps = 9000;
    private const uint BuiltInHexdump = 9001;
    private const uint FolderIdMyMaps = 0;
    private const uint FolderIdHexdump = 1;
    private const uint FirstUserFolderId = 10;
    private const int RadixDec = 10;

    public static Kp292PreparedPack Prepare(MapPack pack, KpWriteOptions options)
    {
        var staged = new List<(
            MapEntry Map,
            string KpName,
            string KpId,
            string KpComment,
            int WrittenRadix,
            string? WrittenFolder)>(pack.Maps.Count);
        var skipped = new List<SkippedItem>();
        var folderNames = new SortedSet<string>(StringComparer.Ordinal);
        var rawFoldersSeen = new HashSet<string>(StringComparer.Ordinal);
        int replacedFolderChars = 0;

        foreach (MapEntry map in pack.Maps)
        {
            if (!TryValidateMap(map, options.BinSize, out string? reason))
            {
                skipped.Add(new SkippedItem(map.Index, map.DisplayTitle, reason!));
                continue;
            }

            // Row-major and column-major layouts are identical for 1x1 and 1xN; format 292 always reads them back as row-major.
            MapEntry normalizedMap = map.Shape is Shape.Scalar or Shape.Curve && map.ColumnMajor
                ? map with { ColumnMajor = false }
                : map;

            var (kpName, kpId, kpComment) = ApplyNaming(normalizedMap, options.Naming, pack.SourceFormat);
            int writtenRadix = normalizedMap.DisplayRadix is 10 or 16 or 2 ? normalizedMap.DisplayRadix : RadixDec;
            string? writtenFolder = null;
            if (!string.IsNullOrEmpty(normalizedMap.Folder))
            {
                byte[] encodedFolder = KpContainer.EncodeCp1252(normalizedMap.Folder, out int folderReplaced);
                writtenFolder = KpContainer.DecodeCp1252(encodedFolder);
                if (rawFoldersSeen.Add(normalizedMap.Folder))
                    replacedFolderChars += folderReplaced;
                folderNames.Add(writtenFolder);
            }

            staged.Add((normalizedMap, kpName, kpId, kpComment, writtenRadix, writtenFolder));
        }

        var folderIdMap = new Dictionary<string, uint>(folderNames.Count, StringComparer.Ordinal);
        var folders = new List<Kp292FolderEntry>(folderNames.Count + 2)
        {
            new(FolderIdHexdump, BuiltInHexdump, "Hexdump"),
            new(FolderIdMyMaps, BuiltInMyMaps, "My maps"),
        };

        uint nextFolderId = FirstUserFolderId;
        foreach (string name in folderNames)
        {
            folderIdMap[name] = nextFolderId;
            folders.Add(new Kp292FolderEntry(nextFolderId, 0u, name));
            nextFolderId++;
        }

        var kept = new List<Kp292PreparedMap>(staged.Count);
        foreach (var item in staged)
        {
            uint folderId = item.WrittenFolder is not null && folderIdMap.TryGetValue(item.WrittenFolder, out uint fid)
                ? fid
                : FolderIdMyMaps;

            kept.Add(new Kp292PreparedMap(
                Map: item.Map,
                FolderId: folderId,
                KpName: item.KpName,
                KpId: item.KpId,
                KpComment: item.KpComment,
                WrittenName: KpContainer.SanitizeCp1252(item.KpName),
                WrittenId: KpContainer.SanitizeCp1252(item.KpId),
                WrittenComment: KpContainer.SanitizeCp1252(item.KpComment),
                WrittenRadix: item.WrittenRadix,
                WrittenFolder: item.WrittenFolder,
                WrittenUnit: KpContainer.SanitizeCp1252(item.Map.Unit),
                Label: !string.IsNullOrWhiteSpace(item.KpName)
                    ? item.KpName
                    : (!string.IsNullOrWhiteSpace(item.KpId) ? item.KpId : $"Map {item.Map.Index + 1}")));
        }

        return new Kp292PreparedPack(kept, skipped, folders, replacedFolderChars);
    }

    private static (string KpName, string KpId, string KpComment) ApplyNaming(
        MapEntry map,
        KpNaming naming,
        MapFormat sourceFormat)
    {
        // KP sources keep Id and Comment (Description) as separate fields; preserve both under AsIs.
        if (sourceFormat == MapFormat.Kp && naming == KpNaming.AsIs)
            return (map.Name, map.Id ?? string.Empty, map.Description);

        string secondary = !string.IsNullOrWhiteSpace(map.Id) ? map.Id : map.Description;
        string comment = !string.IsNullOrWhiteSpace(map.Id) ? map.Description : string.Empty;
        return naming switch
        {
            KpNaming.AsIs => (map.Name, secondary, comment),
            KpNaming.SwapIfIdPresent => !string.IsNullOrWhiteSpace(secondary)
                ? (secondary, map.Name, comment)
                : (map.Name, secondary, comment),
            KpNaming.DescriptionAsName => ApplyDescriptionAsName(map),
            _ => (map.Name, secondary, comment),
        };
    }

    private static (string KpName, string KpId, string KpComment) ApplyDescriptionAsName(MapEntry map)
    {
        string description = !string.IsNullOrWhiteSpace(map.Description)
            ? map.Description
            : (map.Id ?? string.Empty);
        string symbol = map.Name;
        string kpName = !string.IsNullOrWhiteSpace(description) ? description : symbol;
        return (kpName, symbol, string.Empty);
    }

    private static bool TryValidateMap(MapEntry map, uint binSize, out string? reason)
    {
        if (map.Rows <= 0 || map.Cols <= 0)
        {
            reason = $"empty map ({map.Rows} x {map.Cols})";
            return false;
        }

        if (map.Rows > Constants.MaxAxisPoints || map.Cols > Constants.MaxAxisPoints)
        {
            reason = $"axis over {Constants.MaxAxisPoints} points ({map.Rows} x {map.Cols})";
            return false;
        }

        if (!KpContainer.TryCellToKp(map.Cell, out _, out _))
        {
            reason = $"unsupported cell type ({map.Cell})";
            return false;
        }

        if (!map.Scale.IsFinite || map.Scale.Factor == 0.0)
        {
            reason = "non-finite or zero scale factor";
            return false;
        }

        if (!map.Scale.HasFiniteRange(map.Cell, map.Signed))
        {
            reason = "scale range overflows f64";
            return false;
        }

        if (map.Offset < 0)
        {
            reason = $"negative offset ({map.Offset})";
            return false;
        }

        switch (map.Shape)
        {
            case Shape.Scalar when map.Rows != 1 || map.Cols != 1:
                reason = $"single value with {map.Rows} x {map.Cols} cells";
                return false;

            case Shape.Scalar when map.X is DataAxis or LabelAxis || map.Y is DataAxis or LabelAxis:
                reason = "single value with an axis: a format-292 single value has no axes";
                return false;

            case Shape.Scalar:
                break;

            case Shape.Curve when map.Rows != 1:
                reason = $"curve with {map.Rows} rows";
                return false;

            case Shape.Curve when map.Y is DataAxis:
                reason = "one-row map with a row axis stored in the BIN: a format-292 curve has no row axis";
                return false;

            case Shape.Curve:
                break;

            case Shape.Map when map.Rows == 1 && !map.ColumnMajor && map.Y is not DataAxis:
                reason = "one-row table without a row axis stored in the BIN: format 292 reads it back as a curve";
                return false;

            case Shape.Map:
                break;

            default:
                reason = $"unsupported shape ({map.Shape})";
                return false;
        }

        ulong byteSize = (ulong)map.Rows * (ulong)map.Cols * (ulong)map.Cell.ByteSize();
        if (!KpContainer.FitsBin((uint)map.Offset, byteSize, binSize))
        {
            reason = $"data 0x{map.Offset:X}..0x{(ulong)map.Offset + byteSize:X} lies outside {binSize}-byte BIN";
            return false;
        }

        if (!TryValidateAxis("X", map.X, map.Cols, binSize, out reason) ||
            !TryValidateAxis("Y", map.Y, map.Rows, binSize, out reason))
        {
            return false;
        }

        reason = null;
        return true;
    }

    private static bool TryValidateAxis(string label, Axis? axis, int expectedCount, uint binSize, out string? reason)
    {
        if (axis is null)
        {
            reason = null;
            return true;
        }

        if (axis.Count != expectedCount)
        {
            reason = $"{label} axis count {axis.Count} != {expectedCount}";
            return false;
        }

        if (axis is DataAxis da)
        {
            if (!KpContainer.TryCellToKp(da.Cell, out _, out _))
            {
                reason = $"{label} axis has unsupported cell type ({da.Cell})";
                return false;
            }

            if (da.Reverse)
            {
                reason = $"{label} axis stored backwards is not supported in format 292";
                return false;
            }

            if (da.Reciprocal)
            {
                reason = $"{label} axis shown as 1/x is not supported in format 292";
                return false;
            }

            if (da.Offset < 0)
            {
                reason = $"{label} axis has negative offset ({da.Offset})";
                return false;
            }

            if (!da.Scale.IsFinite || da.Scale.Factor == 0.0 || !da.Scale.HasFiniteRange(da.Cell, da.Signed))
            {
                reason = $"{label} axis has unusable scale";
                return false;
            }

            ulong axBytes = (ulong)da.Count * (ulong)da.Cell.ByteSize();
            if (!KpContainer.FitsBin((uint)da.Offset, axBytes, binSize))
            {
                reason = $"{label} axis 0x{da.Offset:X} ({axBytes} bytes) lies outside BIN";
                return false;
            }
        }

        reason = null;
        return true;
    }
}

using System.Globalization;

namespace MapPackCore.Kp;

/// <summary>Read-back round-trip verifier for serialized WinOLS format-292 .kp files.</summary>
internal static class Kp292Verifier
{
    public static bool TryVerifyRoundTrip(
        IReadOnlyList<Kp292PreparedMap> expected,
        byte[] kpBytes,
        uint binSize,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        out string? error)
    {
        ReadResult readBack = KpCodec.Read(kpBytes, (int)binSize);
        if (!readBack.IsSuccess || readBack.Pack is null)
        {
            error = $"Round-trip read failed: {readBack.Error}";
            return false;
        }

        if (readBack.Skipped.Count > 0)
        {
            SkippedItem first = readBack.Skipped[0];
            error = $"Round-trip skipped {readBack.Skipped.Count} maps (first: \"{first.Name}\": {first.Reason}).";
            return false;
        }

        if (readBack.Notes.Count > 0)
        {
            error = $"Round-trip emitted unexpected warning: {readBack.Notes[0]}";
            return false;
        }

        if (readBack.Pack.Maps.Count != expected.Count)
        {
            error = $"Round-trip map count mismatch: wrote {expected.Count}, read {readBack.Pack.Maps.Count}.";
            return false;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            Kp292PreparedMap want = expected[i];
            MapEntry wantMap = want.Map;
            MapEntry got = readBack.Pack.Maps[i];

            bool sameMeta =
                string.Equals(want.WrittenName, got.Name, StringComparison.Ordinal) &&
                string.Equals(want.WrittenId, got.Id ?? string.Empty, StringComparison.Ordinal) &&
                string.Equals(want.WrittenComment, got.Description, StringComparison.Ordinal) &&
                string.Equals(want.WrittenFolder, got.Folder, StringComparison.Ordinal) &&
                string.Equals(want.WrittenUnit, got.Unit, StringComparison.Ordinal) &&
                Math.Clamp(wantMap.Decimals, 0, 12) == got.Decimals &&
                want.WrittenRadix == got.DisplayRadix &&
                wantMap.Shape == got.Shape &&
                wantMap.Rows == got.Rows &&
                wantMap.Cols == got.Cols &&
                wantMap.ColumnMajor == got.ColumnMajor &&
                wantMap.Offset == got.Offset &&
                wantMap.Cell == got.Cell &&
                wantMap.Signed == got.Signed &&
                BitConverter.DoubleToInt64Bits(wantMap.Scale.Factor) == BitConverter.DoubleToInt64Bits(got.Scale.Factor) &&
                BitConverter.DoubleToInt64Bits(wantMap.Scale.Offset) == BitConverter.DoubleToInt64Bits(got.Scale.Offset);

            if (!sameMeta)
            {
                error = $"Round-trip metadata mismatch on map \"{want.Label}\".";
                return false;
            }

            if (!TryVerifyAxisEq(want.Label, "X", wantMap.Shape, wantMap.X, got.X, wantMap.Cols, hasVerifyBin, verifyBin, out error) ||
                !TryVerifyAxisEq(want.Label, "Y", wantMap.Shape, wantMap.Y, got.Y, wantMap.Rows, hasVerifyBin, verifyBin, out error))
            {
                return false;
            }

            if (hasVerifyBin)
            {
                double[]? wantVals = wantMap.TryReadPhysicalValues(verifyBin);
                double[]? gotVals = got.TryReadPhysicalValues(verifyBin);
                if (wantVals is null || gotVals is null)
                {
                    error = $"Round-trip BIN decode failed on map \"{want.Label}\".";
                    return false;
                }

                if (wantVals.Length != gotVals.Length)
                {
                    error = $"Round-trip BIN cell count differs on map \"{want.Label}\".";
                    return false;
                }

                for (int c = 0; c < wantVals.Length; c++)
                {
                    if (BitConverter.DoubleToInt64Bits(wantVals[c]) != BitConverter.DoubleToInt64Bits(gotVals[c]))
                    {
                        error = $"Round-trip BIN cell value differs at cell {c} on map \"{want.Label}\".";
                        return false;
                    }
                }
            }
        }

        error = null;
        return true;
    }

    internal static bool TryVerifyAxisEq(
        string mapLabel,
        string side,
        Shape wantShape,
        Axis? want,
        Axis? got,
        int expectedCount,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        out string? error)
    {
        error = null;
        bool isCurveY = wantShape == Shape.Curve && string.Equals(side, "Y", StringComparison.Ordinal);

        switch (want, got)
        {
            case (null, null) when wantShape == Shape.Scalar:
                return true;

            case (DataAxis w, DataAxis g):
                if (w.Offset != g.Offset ||
                    w.Cell != g.Cell ||
                    w.Signed != g.Signed ||
                    w.Count != g.Count ||
                    Math.Clamp(w.Decimals, 0, 12) != g.Decimals ||
                    !string.Equals(KpContainer.SanitizeCp1252(w.Name), g.Name, StringComparison.Ordinal) ||
                    !string.Equals(KpContainer.SanitizeCp1252(w.Unit), g.Unit, StringComparison.Ordinal) ||
                    BitConverter.DoubleToInt64Bits(w.Scale.Factor) != BitConverter.DoubleToInt64Bits(g.Scale.Factor) ||
                    BitConverter.DoubleToInt64Bits(w.Scale.Offset) != BitConverter.DoubleToInt64Bits(g.Scale.Offset))
                {
                    error = $"{mapLabel} {side} EEPROM axis mismatch.";
                    return false;
                }

                if (hasVerifyBin && !TryVerifyDataAxisBinPoints(mapLabel, side, w, g, verifyBin, out error))
                    return false;

                return true;

            case (IndexAxis w, IndexAxis g) when isCurveY && w.Count == 1 && g.Count == 1:
                return true;

            case (IndexAxis w, IndexAxis g) when !isCurveY && w.Count == g.Count:
                if (!string.Equals(KpContainer.SanitizeCp1252(w.Name), g.Name, StringComparison.Ordinal))
                {
                    error = $"{mapLabel} {side} index axis metadata mismatch.";
                    return false;
                }
                return true;

            case (LabelAxis w, LabelAxis g):
                if (!string.Equals(KpContainer.SanitizeCp1252(w.Name), g.Name, StringComparison.Ordinal) ||
                    !string.Equals(KpContainer.SanitizeCp1252(w.Unit), g.Unit, StringComparison.Ordinal))
                {
                    error = $"{mapLabel} {side} free-editable axis metadata mismatch.";
                    return false;
                }

                if (w.Labels.Count != g.Labels.Count)
                {
                    error = $"{mapLabel} {side} free-editable axis count mismatch.";
                    return false;
                }

                for (int i = 0; i < w.Labels.Count; i++)
                {
                    if (!TryGetLabelNumeric(w, i, out double v1) || !TryGetLabelNumeric(g, i, out double v2))
                    {
                        error = $"{mapLabel} {side} free-editable label could not be parsed at point {i}.";
                        return false;
                    }

                    // Free-editable KP values are stored as 32-bit IEEE float.
                    if ((v1 != 0.0 && v2 == 0.0) || (v1 == 0.0 && v2 != 0.0))
                    {
                        error = $"{mapLabel} {side} free-editable label {v1} != {v2} at point {i}.";
                        return false;
                    }

                    double tol = v1 == 0.0
                        ? 0.0
                        : Math.Max(1e-5 * Math.Abs(v1), float.Epsilon * 2.0);
                    if (Math.Abs(v1 - v2) > tol)
                    {
                        error = $"{mapLabel} {side} free-editable label {v1} != {v2} at point {i}.";
                        return false;
                    }
                }
                return true;

            // Curve Y axis is always unused in format 292 and reads back as Index(1).
            case (LabelAxis w, IndexAxis g) when isCurveY && w.Labels.Count == 1 && g.Count == 1:
                return true;

            // Non-numeric or unrepresentable label axis falls back to an ordinal index axis of the same count.
            case (LabelAxis w, IndexAxis g)
                when !isCurveY && w.Labels.Count == g.Count && !Kp292Writer.TryBuildFreeEditableBytes(w, g.Count, out _):
                if (!string.Equals(KpContainer.SanitizeCp1252(w.Name), g.Name, StringComparison.Ordinal))
                {
                    error = $"{mapLabel} {side} ordinal fallback axis metadata mismatch.";
                    return false;
                }
                return true;

            // Omitted axis on a curve/map writes unused DS_ORDINAL and reads back as Index(expectedCount).
            case (null, IndexAxis g) when wantShape != Shape.Scalar && g.Count == expectedCount:
                return true;

            // Scalar with an explicit Index(1) writes unused axis and reads back as null.
            case (IndexAxis w, null) when wantShape == Shape.Scalar && w.Count == 1:
                return true;

            default:
                error = $"{mapLabel} {side} axis kind mismatch: want {want?.GetType().Name ?? "null"}, got {got?.GetType().Name ?? "null"}.";
                return false;
        }
    }

    private static bool TryVerifyDataAxisBinPoints(
        string mapLabel,
        string side,
        DataAxis want,
        DataAxis got,
        ReadOnlySpan<byte> bin,
        out string? error)
    {
        int wStep = want.Cell.ByteSize();
        int gStep = got.Cell.ByteSize();
        for (int i = 0; i < want.Count; i++)
        {
            if (!want.Cell.TryReadRaw(bin, want.Offset + i * wStep, want.Signed, out double wRaw) ||
                !got.Cell.TryReadRaw(bin, got.Offset + i * gStep, got.Signed, out double gRaw))
            {
                error = $"{mapLabel} {side} axis BIN decode failed at point {i}.";
                return false;
            }

            double wPhys = want.Scale.ToPhysical(wRaw);
            double gPhys = got.Scale.ToPhysical(gRaw);
            if (BitConverter.DoubleToInt64Bits(wPhys) != BitConverter.DoubleToInt64Bits(gPhys))
            {
                error = $"{mapLabel} {side} axis BIN value differs at point {i}.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryGetLabelNumeric(LabelAxis axis, int index, out double value)
    {
        if (axis.NumericValues is { Count: int count } && count == axis.Labels.Count)
        {
            value = axis.NumericValues[index];
            return double.IsFinite(value);
        }

        return double.TryParse(axis.Labels[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }
}

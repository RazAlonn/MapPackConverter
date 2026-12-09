using System.Globalization;
using System.Runtime.CompilerServices;

namespace MapPackCore.A2l;

internal sealed record ResolvedCompu
{
    public string Name { get; init; } = string.Empty;
    public A2lCompuKind SourceKind { get; init; }
    public LinearScale Scale { get; init; } = LinearScale.Identity;
    public bool ShowsPhysical { get; init; }
    public bool HasUnusableLinearScale { get; init; }
    public (double Factor, double Offset)? DegenerateLinear { get; init; }
    public string Unit { get; init; } = string.Empty;
    public int Decimals { get; init; } = 2;
    public ConversionNote? Note { get; init; }
    public (double B, double C, double E, double F)? RationalCoeffs { get; init; }
    public A2lCompuTab? CompuTab { get; init; }
    public (double Raw, double Phys)[]? SortedCompuTabPairs { get; init; }
    public IReadOnlyDictionary<double, double>? ExactCompuTabLookup { get; init; }
    public A2lCompuVTab? CompuVTab { get; init; }
    public A2lCompuVTabRange? CompuVTabRange { get; init; }

    /// <summary>
    /// Evaluates a raw cell value to a displayable physical string (and numeric value when applicable).
    /// Returns false if evaluation divides by zero or produces a non-finite result.
    /// Sets <paramref name="usedRawFallback"/> when the conversion cannot map the value and falls back to raw.
    /// </summary>
    public bool TryFormatPhysical(
        double raw,
        out string text,
        out double? numericValue,
        out bool usedRawFallback)
    {
        text = string.Empty;
        numericValue = null;
        usedRawFallback = false;

        if (!double.IsFinite(raw))
            return false;

        if (ShowsPhysical)
        {
            double phys = Scale.ToPhysical(raw);
            if (!double.IsFinite(phys))
                return false;
            numericValue = phys;
            text = FormatNumber(phys, Decimals);
            return true;
        }

        if (HasUnusableLinearScale)
        {
            if (DegenerateLinear is { } lin && double.IsFinite(lin.Factor) && double.IsFinite(lin.Offset))
            {
                double phys = lin.Factor * raw + lin.Offset;
                if (!double.IsFinite(phys))
                    return false;
                numericValue = phys;
                text = FormatNumber(phys, Decimals);
                return true;
            }

            return false;
        }

        if (RationalCoeffs is { } r)
        {
            double denom = r.B - r.E * raw;
            if (denom == 0.0)
                return false;
            double phys = (r.F * raw - r.C) / denom;
            if (!double.IsFinite(phys))
                return false;
            numericValue = phys;
            text = FormatNumber(phys, Decimals);
            return true;
        }

        if (CompuVTab is not null)
        {
            foreach (var (val, label) in CompuVTab.Pairs)
            {
                if (val == raw)
                {
                    text = label;
                    return true;
                }
            }

            if (CompuVTab.DefaultValue is not null)
            {
                text = CompuVTab.DefaultValue;
                return true;
            }

            usedRawFallback = true;
            numericValue = raw;
            text = FormatRawNumber(raw);
            return true;
        }

        if (CompuVTabRange is not null)
        {
            foreach (var (lo, hi, label) in CompuVTabRange.Triples)
            {
                if (raw >= lo && raw <= hi)
                {
                    text = label;
                    return true;
                }
            }

            if (CompuVTabRange.DefaultValue is not null)
            {
                text = CompuVTabRange.DefaultValue;
                return true;
            }

            usedRawFallback = true;
            numericValue = raw;
            text = FormatRawNumber(raw);
            return true;
        }

        if (CompuTab is not null)
        {
            if (CompuTab.Interpolate)
            {
                if (SortedCompuTabPairs is { Length: > 0 } sorted)
                {
                    double phys = Interpolate(sorted, raw);
                    if (!double.IsFinite(phys))
                        return false;
                    numericValue = phys;
                    text = FormatNumber(phys, Decimals);
                    return true;
                }
            }
            else if (TryLookupNoIntp(raw, out double matched))
            {
                if (!double.IsFinite(matched))
                    return false;
                numericValue = matched;
                text = FormatNumber(matched, Decimals);
                return true;
            }

            if (CompuTab.DefaultNumeric is { } defNum && double.IsFinite(defNum))
            {
                numericValue = defNum;
                text = FormatNumber(defNum, Decimals);
                return true;
            }

            if (CompuTab.DefaultValue is not null)
            {
                text = CompuTab.DefaultValue;
                return true;
            }
        }

        usedRawFallback = true;
        numericValue = raw;
        text = FormatRawNumber(raw);
        return true;
    }

    internal static string FormatNumber(double value, int places)
    {
        int p = Math.Clamp(places, 0, 8);
        string text = value.ToString($"F{p}", CultureInfo.InvariantCulture);
        if (text.StartsWith('-'))
        {
            bool allZero = true;
            for (int i = 1; i < text.Length; i++)
            {
                if (text[i] != '0' && text[i] != '.')
                {
                    allZero = false;
                    break;
                }
            }

            if (allZero)
                return text[1..];
        }

        return text;
    }

    private static string FormatRawNumber(double value)
    {
        if (Math.Truncate(value) == value)
            return FormatNumber(value, 0);
        return value.ToString("G9", CultureInfo.InvariantCulture);
    }

    private bool TryLookupNoIntp(double raw, out double phys)
    {
        if (ExactCompuTabLookup is not null)
            return ExactCompuTabLookup.TryGetValue(raw, out phys);

        IReadOnlyList<(double Raw, double Phys)> pairs = CompuTab!.Pairs;
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i].Raw == raw)
            {
                phys = pairs[i].Phys;
                return true;
            }
        }

        phys = 0;
        return false;
    }

    private static double Interpolate((double Raw, double Phys)[] sorted, double x)
    {
        if (x <= sorted[0].Raw)
            return sorted[0].Phys;
        if (x >= sorted[^1].Raw)
            return sorted[^1].Phys;

        // Invariant: sorted[lo].Raw < x <= sorted[hi].Raw.
        int lo = 0;
        int hi = sorted.Length - 1;
        while (lo + 1 < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sorted[mid].Raw < x)
                lo = mid;
            else
                hi = mid;
        }

        var (x0, y0) = sorted[lo];
        var (x1, y1) = sorted[hi];
        if (x == x1)
            return y1;

        return y0 + (y1 - y0) * (x - x0) / (x1 - x0);
    }
}

internal static class CompuResolver
{
    private static readonly ConditionalWeakTable<A2lCompuTab, (double Raw, double Phys)[]> s_sortedTabCache = new();
    private static readonly ConditionalWeakTable<A2lCompuTab, Dictionary<double, double>> s_exactTabCache = new();
    /// <summary>
    /// Resolves an A2L COMPU_METHOD by name into a linear scale (when exact) or a raw-shown fallback
    /// with an explanatory <see cref="ConversionNote"/> so non-linear/table/verbal maps are never dropped.
    /// </summary>
    public static bool TryResolve(
        A2lDocument doc,
        string methodName,
        string? formatOverride,
        string? unitOverride,
        out ResolvedCompu? resolved,
        out string? error)
    {
        resolved = null;
        error = null;

        if (methodName == "NO_COMPU_METHOD")
        {
            resolved = new ResolvedCompu
            {
                Name = methodName,
                SourceKind = A2lCompuKind.Identical,
                Scale = LinearScale.Identity,
                ShowsPhysical = true,
                Unit = unitOverride ?? string.Empty,
                Decimals = ParseDecimals(formatOverride),
            };
            return true;
        }

        if (!doc.CompuMethods.TryGetValue(methodName, out A2lCompuMethod? method))
        {
            error = $"conversion '{methodName}' not found";
            return false;
        }

        string unit = !string.IsNullOrEmpty(unitOverride) ? unitOverride : method.Unit;
        int decimals = ParseDecimals(!string.IsNullOrEmpty(formatOverride) ? formatOverride : method.Format);

        switch (method.Kind)
        {
            case A2lCompuKind.Identical:
                resolved = new ResolvedCompu
                {
                    Name = method.Name,
                    SourceKind = A2lCompuKind.Identical,
                    Scale = LinearScale.Identity,
                    ShowsPhysical = true,
                    Unit = unit,
                    Decimals = decimals,
                };
                return true;

            case A2lCompuKind.Linear:
            {
                var (a, b) = method.CoeffsLinear!.Value;
                double cleanB = b == 0.0 ? 0.0 : b;
                if (double.IsFinite(a) && double.IsFinite(b) && a != 0.0)
                {
                    resolved = new ResolvedCompu
                    {
                        Name = method.Name,
                        SourceKind = A2lCompuKind.Linear,
                        Scale = new LinearScale(a, cleanB),
                        ShowsPhysical = true,
                        Unit = unit,
                        Decimals = decimals,
                    };
                }
                else
                {
                    resolved = RawFallback(
                        method.Name,
                        A2lCompuKind.Linear,
                        unit,
                        decimals,
                        $"LINEAR conversion '{method.Name}' has non-usable coefficients (a={a}, b={b}); shown as raw values.") with
                    {
                        HasUnusableLinearScale = true,
                        DegenerateLinear = (a == 0.0 && double.IsFinite(b)) ? (0.0, cleanB) : null,
                    };
                }

                return true;
            }

            case A2lCompuKind.RatFunc:
            {
                IReadOnlyList<double> c = method.Coeffs!;
                double a = c[0], b = c[1], cc = c[2], d = c[3], e = c[4], f = c[5];

                // ASAP2 RAT_FUNC: int = (a*p^2 + b*p + c) / (d*p^2 + e*p + f).
                // Linear when a=0, d=0, e=0, b!=0, f!=0 => p = (f/b)*int + (-c/b).
                if (a == 0.0 && d == 0.0 && e == 0.0)
                {
                    if (b != 0.0)
                    {
                        double factor = f / b;
                        double offset = -cc / b;
                        double cleanOffset = offset == 0.0 ? 0.0 : offset;
                        if (double.IsFinite(factor) && double.IsFinite(offset) && factor != 0.0)
                        {
                            resolved = new ResolvedCompu
                            {
                                Name = method.Name,
                                SourceKind = A2lCompuKind.RatFunc,
                                Scale = new LinearScale(factor, cleanOffset),
                                ShowsPhysical = true,
                                Unit = unit,
                                Decimals = decimals,
                            };
                            return true;
                        }

                        if (factor == 0.0 && double.IsFinite(offset))
                        {
                            resolved = RawFallback(
                                method.Name,
                                A2lCompuKind.RatFunc,
                                unit,
                                decimals,
                                $"RAT_FUNC conversion '{method.Name}' has zero slope; no usable linear factor.") with
                            {
                                HasUnusableLinearScale = true,
                                DegenerateLinear = (0.0, cleanOffset),
                            };
                            return true;
                        }
                    }

                    resolved = RawFallback(
                        method.Name,
                        A2lCompuKind.RatFunc,
                        unit,
                        decimals,
                        $"RAT_FUNC conversion '{method.Name}' has non-invertible linear coefficients.") with
                    {
                        HasUnusableLinearScale = true,
                    };
                    return true;
                }

                (double B, double C, double E, double F)? rational = (a == 0.0 && d == 0.0)
                    ? (b, cc, e, f)
                    : null;

                resolved = RawFallback(
                    method.Name,
                    A2lCompuKind.RatFunc,
                    unit,
                    decimals,
                    $"Curved RAT_FUNC conversion '{method.Name}' is non-linear; shown as raw values.") with
                {
                    RationalCoeffs = rational,
                };
                return true;
            }

            case A2lCompuKind.Form:
            {
                string expr = string.IsNullOrWhiteSpace(method.Formula) ? string.Empty : $" ({method.Formula})";
                resolved = RawFallback(
                    method.Name,
                    A2lCompuKind.Form,
                    unit,
                    decimals,
                    $"Formula conversion '{method.Name}'{expr} is non-linear; shown as raw values.");
                return true;
            }

            case A2lCompuKind.TabIntp:
            case A2lCompuKind.TabNoIntp:
            {
                string tabName = method.CompuTabRef ?? string.Empty;
                doc.CompuTabs.TryGetValue(tabName, out A2lCompuTab? tab);
                string kindLabel = method.Kind == A2lCompuKind.TabIntp ? "Interpolated table (TAB_INTP)" : "Lookup table (TAB_NOINTP)";
                string noteMsg = tab is null
                    ? $"{kindLabel} conversion '{method.Name}' (table '{tabName}' not found) is shown as raw values."
                    : $"{kindLabel} conversion '{method.Name}' (table '{tabName}') is non-linear; shown as raw values.";

                (double Raw, double Phys)[]? sortedPairs = null;
                IReadOnlyDictionary<double, double>? exactLookup = null;
                if (tab is not null && tab.Pairs.Count > 0)
                {
                    if (tab.Interpolate)
                        sortedPairs = GetOrBuildSortedPairs(tab);
                    else if (tab.Pairs.Count > 16)
                        exactLookup = GetOrBuildExactLookup(tab);
                }

                resolved = RawFallback(
                    method.Name,
                    method.Kind,
                    unit,
                    decimals,
                    noteMsg) with
                {
                    CompuTab = tab,
                    SortedCompuTabPairs = sortedPairs,
                    ExactCompuTabLookup = exactLookup,
                };
                return true;
            }

            case A2lCompuKind.TabVerb:
            {
                string tabName = method.CompuTabRef ?? string.Empty;
                doc.CompuVTabs.TryGetValue(tabName, out A2lCompuVTab? vtab);
                A2lCompuVTabRange? range = null;
                if (vtab is null)
                    doc.CompuVTabRanges.TryGetValue(tabName, out range);

                string noteMsg = vtab is null && range is null
                    ? $"Verbal text table (TAB_VERB) conversion '{method.Name}' (table '{tabName}' not found) is shown as raw values."
                    : $"Verbal text table (TAB_VERB) conversion '{method.Name}' (table '{tabName}') is shown as raw values.";

                resolved = RawFallback(
                    method.Name,
                    A2lCompuKind.TabVerb,
                    unit,
                    decimals,
                    noteMsg) with
                {
                    CompuVTab = vtab,
                    CompuVTabRange = range,
                };
                return true;
            }

            default:
                error = $"unsupported conversion kind {method.Kind} on '{method.Name}'";
                return false;
        }
    }

    /// <summary>
    /// Extracts decimal precision from an ASAP2 FORMAT string such as <c>"%6.2"</c> or <c>"%8.3f"</c>.
    /// Defaults to 2 when missing or malformed; clamped to [0, 8].
    /// </summary>
    public static int ParseDecimals(string? format)
    {
        if (string.IsNullOrEmpty(format))
            return 2;

        int dot = format.LastIndexOf('.');
        if (dot < 0 || dot + 1 >= format.Length)
            return 2;

        ReadOnlySpan<char> tail = format.AsSpan(dot + 1).TrimStart();
        int digitLen = 0;
        while (digitLen < tail.Length && char.IsAsciiDigit(tail[digitLen]))
            digitLen++;

        if (digitLen == 0)
            return 2;

        if (!int.TryParse(tail[..digitLen], NumberStyles.None, CultureInfo.InvariantCulture, out int places))
            return 2;

        return Math.Clamp(places, 0, 8);
    }

    /// <summary>
    /// Computes raw display limits for a non-linear/verbal/table characteristic that is shown in raw units.
    /// For verbal tables, A2L limits are raw values already and are snapped/clamped to the cell type's raw range.
    /// For curved/table/formula conversions, the full cell raw range is used.
    /// </summary>
    public static bool TryComputeRawBounds(
        ResolvedCompu compu,
        double lower,
        double upper,
        string? lowerText,
        string? upperText,
        CellType cell,
        bool signed,
        out double rawLo,
        out double rawHi,
        out string? error)
    {
        rawLo = 0;
        rawHi = 0;
        error = null;

        if (!double.IsFinite(lower) || !double.IsFinite(upper) || lower > upper)
        {
            error = $"A2L limits {lower}..{upper} are upside down or non-finite";
            return false;
        }

        var (typeLow, typeHigh) = cell.RawRange(signed);

        if (compu.SourceKind != A2lCompuKind.TabVerb)
        {
            rawLo = typeLow;
            rawHi = typeHigh;
            return true;
        }

        if (cell.IsFloat())
        {
            double loF = Math.Max(lower, typeLow);
            double hiF = Math.Min(upper, typeHigh);
            if (loF > hiF)
            {
                error = $"A2L limits {lower}..{upper} hold no value of {cell}";
                return false;
            }

            rawLo = loF;
            rawHi = hiF;
            return true;
        }

        const double WholeLimit = 9.0e15;
        long loRaw = (long)Math.Clamp(Math.Ceiling(lower - 1e-6), -WholeLimit, WholeLimit);
        long hiRaw = (long)Math.Clamp(Math.Floor(upper + 1e-6), -WholeLimit, WholeLimit);
        long tLo = (long)typeLow;
        long tHi = (long)typeHigh;

        if (!string.IsNullOrEmpty(lowerText)
            && loRaw - 1 >= tLo && loRaw - 1 <= tHi
            && PrintedRawLimitMeans(lower, loRaw - 1, lowerText))
        {
            loRaw--;
        }

        if (!string.IsNullOrEmpty(upperText)
            && hiRaw + 1 >= tLo && hiRaw + 1 <= tHi
            && PrintedRawLimitMeans(upper, hiRaw + 1, upperText))
        {
            hiRaw++;
        }

        long finalLo = Math.Max(loRaw, tLo);
        long finalHi = Math.Min(hiRaw, tHi);
        if (finalLo > finalHi)
        {
            error = $"A2L limits {lower}..{upper} hold no raw value of {cell}";
            return false;
        }

        rawLo = finalLo;
        rawHi = finalHi;
        return true;
    }

    private static bool PrintedRawLimitMeans(double exact, long candidate, string text)
    {
        double c = candidate;
        if (Math.Abs(c - exact) >= 0.5)
            return false;
        if (!TryHalfUnit(text, out double half))
            return false;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double limit))
            return false;
        return Math.Abs(c - limit) <= half * (1.0 + 1e-9);
    }

    private static bool TryHalfUnit(string text, out double half)
    {
        half = 0;
        ReadOnlySpan<char> s = text.AsSpan().TrimStart(['+', '-']);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return false;

        int expIdx = s.IndexOfAny('e', 'E');
        ReadOnlySpan<char> mantissa = expIdx >= 0 ? s[..expIdx] : s;
        int exponent = 0;
        if (expIdx >= 0 && !int.TryParse(s[(expIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out exponent))
            return false;

        if (mantissa.IsEmpty)
            return false;

        int dotIdx = -1;
        for (int i = 0; i < mantissa.Length; i++)
        {
            char ch = mantissa[i];
            if (ch == '.')
            {
                if (dotIdx >= 0)
                    return false;
                dotIdx = i;
            }
            else if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        int decimals = dotIdx >= 0 ? mantissa.Length - dotIdx - 1 : 0;
        long power = (long)exponent - decimals;
        if (power < -308 || power > 308)
            return false;

        double h = 0.5 * Math.Pow(10.0, (double)power);
        if (!double.IsFinite(h) || h <= 0.0)
            return false;

        half = h;
        return true;
    }

    private static (double Raw, double Phys)[] GetOrBuildSortedPairs(A2lCompuTab tab) =>
        s_sortedTabCache.GetValue(tab, static t =>
        {
            var sorted = new (double Raw, double Phys)[t.Pairs.Count];
            bool alreadySorted = true;
            for (int i = 0; i < t.Pairs.Count; i++)
            {
                sorted[i] = t.Pairs[i];
                if (i > 0 && sorted[i].Raw < sorted[i - 1].Raw)
                    alreadySorted = false;
            }

            if (!alreadySorted)
                Array.Sort(sorted, static (a, b) => a.Raw.CompareTo(b.Raw));

            return sorted;
        });

    private static Dictionary<double, double> GetOrBuildExactLookup(A2lCompuTab tab) =>
        s_exactTabCache.GetValue(tab, static t =>
        {
            var map = new Dictionary<double, double>(t.Pairs.Count);
            for (int i = 0; i < t.Pairs.Count; i++)
                map.TryAdd(t.Pairs[i].Raw, t.Pairs[i].Phys);
            return map;
        });

    private static ResolvedCompu RawFallback(
        string name,
        A2lCompuKind kind,
        string unit,
        int decimals,
        string noteMessage) =>
        new()
        {
            Name = name,
            SourceKind = kind,
            Scale = LinearScale.Identity,
            ShowsPhysical = false,
            Unit = unit,
            Decimals = decimals,
            Note = new ConversionNote(noteMessage),
        };
}

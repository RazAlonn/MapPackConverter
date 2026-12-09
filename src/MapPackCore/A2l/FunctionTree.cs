namespace MapPackCore.A2l;

/// <summary>
/// Builds a folder path per characteristic from ASAP2 FUNCTION and GROUP hierarchies (guarding against cycles).
/// Priority: FUNCTION DEF_CHARACTERISTIC (file order) > FUNCTION REF_CHARACTERISTIC > GROUP REF_CHARACTERISTIC.
/// </summary>
internal static class FunctionTree
{
    public const string PathSeparator = "/";

    public static IReadOnlyDictionary<string, string> BuildFolderMap(A2lDocument doc) =>
        BuildFolderMap(doc.Functions, doc.Groups);

    private readonly record struct PathSlice(string Source, int Length);

    public static IReadOnlyDictionary<string, string> BuildFolderMap(
        IReadOnlyList<A2lFunction> functions,
        IReadOnlyList<A2lGroup> groups)
    {
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        var chain = new List<string>(8);
        var visited = new Dictionary<string, int>(StringComparer.Ordinal);

        if (functions.Count > 0)
        {
            var funcParents = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (A2lFunction fn in functions)
            {
                foreach (string child in fn.SubFunctions)
                {
                    if (child != fn.Name)
                        funcParents.TryAdd(child, fn.Name);
                }
            }

            var funcPathCache = new Dictionary<string, PathSlice>(StringComparer.Ordinal);
            var funcCycleCache = new Dictionary<string, string>(StringComparer.Ordinal);

            // Pass 1: DEF_CHARACTERISTIC (owning function in file order wins).
            foreach (A2lFunction fn in functions)
            {
                if (!HasUnassigned(fn.DefCharacteristics, folders))
                    continue;
                string path = ResolvePath(fn.Name, funcParents, funcPathCache, funcCycleCache, chain, visited);
                foreach (string ch in fn.DefCharacteristics)
                    folders.TryAdd(ch, path);
            }

            // Pass 2: REF_CHARACTERISTIC fallback if not defined by any function.
            foreach (A2lFunction fn in functions)
            {
                if (!HasUnassigned(fn.RefCharacteristics, folders))
                    continue;
                string path = ResolvePath(fn.Name, funcParents, funcPathCache, funcCycleCache, chain, visited);
                foreach (string ch in fn.RefCharacteristics)
                    folders.TryAdd(ch, path);
            }
        }

        if (groups.Count > 0)
        {
            var rootGroups = new HashSet<string>(StringComparer.Ordinal);
            foreach (A2lGroup grp in groups)
            {
                if (grp.IsRoot)
                    rootGroups.Add(grp.Name);
            }

            var groupParents = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (A2lGroup grp in groups)
            {
                foreach (string child in grp.SubGroups)
                {
                    if (child != grp.Name && !rootGroups.Contains(child))
                        groupParents.TryAdd(child, grp.Name);
                }
            }

            var groupPathCache = new Dictionary<string, PathSlice>(StringComparer.Ordinal);
            var groupCycleCache = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (A2lGroup grp in groups)
            {
                if (!HasUnassigned(grp.RefCharacteristics, folders))
                    continue;
                string path = ResolvePath(grp.Name, groupParents, groupPathCache, groupCycleCache, chain, visited);
                foreach (string ch in grp.RefCharacteristics)
                    folders.TryAdd(ch, path);
            }
        }

        return folders;
    }

    private static bool HasUnassigned(IReadOnlyList<string> characteristics, Dictionary<string, string> folders)
    {
        for (int i = 0; i < characteristics.Count; i++)
        {
            if (!folders.ContainsKey(characteristics[i]))
                return true;
        }

        return false;
    }

    private static string ResolvePath(
        string node,
        Dictionary<string, string> parents,
        Dictionary<string, PathSlice> acyclicCache,
        Dictionary<string, string> cycleCache,
        List<string> chain,
        Dictionary<string, int> visited)
    {
        if (acyclicCache.TryGetValue(node, out PathSlice cached))
        {
            if (cached.Length == cached.Source.Length)
                return cached.Source;

            string materialized = cached.Source[..cached.Length];
            acyclicCache[node] = new PathSlice(materialized, materialized.Length);
            return materialized;
        }

        if (cycleCache.TryGetValue(node, out string? cycleCached))
            return cycleCached;

        chain.Clear();
        visited.Clear();
        PathSlice? baseSlice = null;
        int cycleEntryIndex = -1;

        string? current = node;
        while (current is not null)
        {
            if (acyclicCache.TryGetValue(current, out PathSlice hit))
            {
                baseSlice = hit;
                break;
            }

            if (visited.TryGetValue(current, out int seenAt))
            {
                cycleEntryIndex = seenAt;
                break;
            }

            visited.Add(current, chain.Count);
            chain.Add(current);

            if (!parents.TryGetValue(current, out string? parent))
                break;
            current = parent;
        }

        string fullPath;
        if (!baseSlice.HasValue && chain.Count == 1)
        {
            fullPath = chain[0];
        }
        else
        {
            int totalLen = baseSlice.HasValue ? baseSlice.Value.Length : 0;
            bool hasPrefix = baseSlice.HasValue;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                if (hasPrefix)
                    totalLen += PathSeparator.Length;
                totalLen += chain[i].Length;
                hasPrefix = true;
            }

            fullPath = string.Create(totalLen, (baseSlice, chain), static (span, state) =>
            {
                int pos = 0;
                bool wrote = false;
                if (state.baseSlice is { } b)
                {
                    b.Source.AsSpan(0, b.Length).CopyTo(span);
                    pos = b.Length;
                    wrote = true;
                }

                for (int i = state.chain.Count - 1; i >= 0; i--)
                {
                    if (wrote)
                    {
                        PathSeparator.AsSpan().CopyTo(span[pos..]);
                        pos += PathSeparator.Length;
                    }

                    string seg = state.chain[i];
                    seg.AsSpan().CopyTo(span[pos..]);
                    pos += seg.Length;
                    wrote = true;
                }
            });
        }

        // Only nodes strictly outside a cycle have a context-independent prefix path.
        int cacheUpTo = cycleEntryIndex >= 0 ? cycleEntryIndex : chain.Count;
        int offset = baseSlice.HasValue ? baseSlice.Value.Length : 0;
        bool hasSeg = baseSlice.HasValue;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            if (hasSeg)
                offset += PathSeparator.Length;
            offset += chain[i].Length;
            hasSeg = true;

            if (i < cacheUpTo)
                acyclicCache[chain[i]] = new PathSlice(fullPath, offset);
        }

        if (cycleEntryIndex == 0)
            cycleCache[node] = fullPath;

        return fullPath;
    }
}

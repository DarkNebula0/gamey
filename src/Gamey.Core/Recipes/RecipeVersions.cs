namespace Gamey.Core.Recipes;

/// <summary>One feature of a setup: what its lock says, what its recipe's range would give, and the newest file there is.</summary>
public sealed record VersionRow(string Name, FixVersion? Locked, FixVersion? Wanted, FixVersion? Latest, bool ContentChanged)
{
    /// <summary>A newer version exists but the recipe's range keeps it out (or the lock isn't at the newest the range allows).</summary>
    public bool BlockedByRange => Wanted is { } w && Latest is { } l && l > w;
    public bool Behind => Locked is { } c && Wanted is { } w && w > c;
}

/// <summary>An item (feature) whose version differs between a setup's lock and what an update would give, with the setups it touches.</summary>
public sealed record ImpactItem(string Name, FixVersion? From, FixVersion? To, bool Major, bool ContentChangedWithoutBump, IReadOnlyList<string> Setups);

/// <summary>Where a setup stands against its lock: what `gamey recipe status` lists, most urgent first.</summary>
public enum PlaytestState
{
    /// <summary>It doesn't resolve (or its lock can't be read): it can't be played as it is.</summary>
    Broken,
    /// <summary>Something it uses changed since the lock was written: play-test it, then lock it again.</summary>
    ChangedSinceTested,
    /// <summary>`gamey recipe bump` moved its lock; nobody has played it with those versions yet.</summary>
    BumpedUntested,
    /// <summary>It has no lock yet (a new or work-in-progress setup).</summary>
    NotLocked,
    /// <summary>Resolves to exactly what its lock recorded.</summary>
    Tested,
}

/// <summary>One setup a game lists (or one that has a lock): its play-test state, the lock's date and note, and what changed since.</summary>
public sealed record SetupStatus(string Setup, string Game, string? Wip, PlaytestState State, string? Tested, string? Note,
    IReadOnlyList<string> Changes, IReadOnlyList<string> Problems)
{
    public bool IsWip => Wip is not null;
}

/// <summary>`gamey recipe outdated`, `bump`, `impact` and `status`: reading and moving the versions a setup's lock names.</summary>
public static class RecipeVersions
{
    public const string BumpedTested = "bumped (untested)";

    /// <summary>
    /// Every setup the games list, plus any other setup with a lock: which are play-tested as they are now, which changed
    /// since they were tested (and what), which were bumped but not played, which have no lock, which are work in progress.
    /// Nothing here fails: it is the list to look at after changing something shared.
    /// </summary>
    public static IReadOnlyList<SetupStatus> Status(string root)
    {
        var setups = new List<(string Setup, string Game)>();
        foreach (var g in Games.GameDefinition.LoadAll(root))
            foreach (var i in g.Installs)
                if (i.Recipe is { Length: > 0 } r && !setups.Any(s => s.Setup == r)) setups.Add((r, g.Title));
        var locks = Path.Combine(root, RecipeLock.Folder);
        if (Directory.Exists(locks))
            foreach (var f in Directory.EnumerateFiles(locks, "*.yml"))
                if (Path.GetFileNameWithoutExtension(f) is { } s && !setups.Any(x => x.Setup == s)) setups.Add((s, "-"));

        return setups.Select(s => StatusOf(root, s.Setup, s.Game))
            .OrderBy(s => s.IsWip).ThenBy(s => s.State).ThenBy(s => s.Setup, StringComparer.Ordinal).ToList();
    }

    private static SetupStatus StatusOf(string root, string setup, string game)
    {
        var wip = WorkInProgress.ForRecipe(root, setup);
        var file = Path.Combine(root, setup + ".yml");
        if (!File.Exists(file)) return new(setup, game, wip, PlaytestState.Broken, null, null, [], [$"There is no setup file {setup}.yml."]);

        RecipeLockFile? lockFile = null;
        var lockPath = RecipeLock.PathFor(root, setup);
        if (File.Exists(lockPath))
        {
            lockFile = RecipeLock.Read(File.ReadAllText(lockPath), out var problem);
            if (lockFile is null) return new(setup, game, wip, PlaytestState.Broken, null, null, [], [$"The lock can't be read: {problem}"]);
        }
        var r = new RecipeResolver(root).Resolve(File.ReadAllText(file), file);
        var errors = r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => $"{Path.GetFileName(d.File)}:{d.Line}  {d.Message}").ToList();
        var state = errors.Count > 0 ? PlaytestState.Broken
            : lockFile is null ? PlaytestState.NotLocked
            : lockFile.Tested == BumpedTested ? PlaytestState.BumpedUntested
            : r.UntestedChanges.Count > 0 ? PlaytestState.ChangedSinceTested
            : PlaytestState.Tested;
        return new(setup, game, wip, state, lockFile?.Tested, lockFile?.Note, r.UntestedChanges.ToList(), errors);
    }

    private static ResolveResult Resolve(string root, string setup, IReadOnlyDictionary<string, FixVersion>? locked = null, bool ignoreLock = false)
    {
        var file = Path.Combine(root, setup + ".yml");
        if (!File.Exists(file)) throw new InvalidOperationException($"There is no setup called '{setup}' in {root}.");
        return new RecipeResolver(root) { Locked = locked, IgnoreLock = ignoreLock }.Resolve(File.ReadAllText(file), file);
    }

    public static RecipeLockFile ReadLock(string root, string setup)
    {
        var path = RecipeLock.PathFor(root, setup);
        if (!File.Exists(path)) throw new InvalidOperationException($"{setup} has no lock yet. Play-test it, then:  gamey recipe lock {setup}");
        return RecipeLock.Read(File.ReadAllText(path), out var problem) ?? throw new InvalidOperationException($"{setup}'s lock can't be read: {problem}");
    }

    public static IReadOnlyList<VersionRow> Outdated(string root, string setup)
    {
        var lockFile = ReadLock(root, setup);
        var now = Resolve(root, setup);                   // as locked: shows content changes under the same version
        var wanted = Resolve(root, setup, ignoreLock: true);   // as an update would: newest the ranges allow
        var resolver = new RecipeResolver(root);
        var nowFix = RecipeLock.Take(now).Features;
        var wantedFix = RecipeLock.Take(wanted).Features;
        var names = lockFile.Snapshot.Features.Keys.Union(wantedFix.Keys).Order(StringComparer.Ordinal);
        return names.Select(n =>
        {
            lockFile.Snapshot.Features.TryGetValue(n, out var locked);
            var latest = resolver.AvailableVersions(n) is { Count: > 0 } all ? all.Max(a => a.Version) : (FixVersion?)null;
            var changed = locked is not null && nowFix.TryGetValue(n, out var cur) && cur.Version == locked.Version && cur.Hash != locked.Hash && cur.Options.SequenceEqual(locked.Options);
            return new VersionRow(n, locked?.Version, wantedFix.TryGetValue(n, out var w) ? w.Version : null, latest, changed);
        }).ToList();
    }

    /// <summary>
    /// Moves a setup's lock to newer feature versions (the newest its recipe allows; a given version; or the newest file with
    /// <paramref name="latest"/>) and writes it as bumped but not tested. Engine and runtimes stay as locked.
    /// Returns the moves in words, empty when nothing is newer.
    /// </summary>
    public static IReadOnlyList<string> Bump(string root, string setup, string? feature, FixVersion? version, bool latest)
    {
        var lockFile = ReadLock(root, setup);
        var wanted = RecipeLock.Take(Resolve(root, setup, ignoreLock: true)).Features;
        var resolver = new RecipeResolver(root);
        var map = lockFile.Snapshot.Features.ToDictionary(kv => kv.Key, kv => kv.Value.Version);
        var moves = new List<string>();
        foreach (var name in lockFile.Snapshot.Features.Keys.ToList())
        {
            if (feature is not null && name != feature) continue;
            var from = map[name];
            FixVersion? to = version ?? (latest ? (resolver.AvailableVersions(name) is { Count: > 0 } all ? all.Max(a => a.Version) : null)
                : wanted.TryGetValue(name, out var w) ? w.Version : null);
            if (feature is null && version is not null) to = null;   // a version only makes sense with a feature
            if (to is { } t && t != from && (version is not null || t > from)) { map[name] = t; moves.Add($"{name} {from} → {t}"); }
        }
        if (feature is not null && !lockFile.Snapshot.Features.ContainsKey(feature)) throw new InvalidOperationException($"{setup} doesn't use a feature called '{feature}'.");
        if (moves.Count == 0) return moves;

        var after = Resolve(root, setup, locked: map);
        if (after.HasErrors)
            throw new InvalidOperationException(string.Join("\n", after.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => $"{Path.GetFileName(d.File)}:{d.Line}  {d.Message}")));
        var snapshot = RecipeLock.Take(after);
        var kept = new LockSnapshot { Engine = lockFile.Snapshot.Engine };   // engine and runtimes are not versions to bump here
        foreach (var kv in lockFile.Snapshot.Runtimes) kept.Runtimes[kv.Key] = kv.Value;
        foreach (var kv in snapshot.Features) kept.Features[kv.Key] = kv.Value;
        foreach (var kv in snapshot.Patches) kept.Patches[kv.Key] = kv.Value;
        File.WriteAllText(RecipeLock.PathFor(root, setup), RecipeLock.Write(setup, kept, BumpedTested, "Bumped: " + string.Join(", ", moves) + ". Play-test, then: gamey recipe lock " + setup));
        return moves;
    }

    /// <summary>Which games an update of each feature would reach: for every locked setup, what the newest allowed versions change.</summary>
    public static IReadOnlyList<ImpactItem> Impact(string root, string? only = null)
    {
        var byItem = new Dictionary<string, (FixVersion? From, FixVersion? To, bool Major, bool NoBump, List<string> Setups)>();
        var locks = Path.Combine(root, RecipeLock.Folder);
        if (!Directory.Exists(locks)) return [];
        foreach (var setup in Directory.EnumerateFiles(locks, "*.yml").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal))
        {
            var lockFile = ReadLock(root, setup);
            var wanted = RecipeLock.Take(Resolve(root, setup, ignoreLock: true)).Features;
            foreach (var (name, was) in lockFile.Snapshot.Features)
            {
                if (only is not null && name != only) continue;
                if (!wanted.TryGetValue(name, out var now)) continue;
                var bumped = now.Version != was.Version;
                var noBump = !bumped && now.Hash != was.Hash && now.Options.SequenceEqual(was.Options);
                if (!bumped && !noBump) continue;
                var key = $"{name} {was.Version} {now.Version} {noBump}";
                if (!byItem.TryGetValue(key, out var item)) byItem[key] = item = (was.Version, now.Version, now.Version.Major != was.Version.Major, noBump, new List<string>());
                item.Setups.Add(setup);
            }
        }
        return byItem.Select(kv => new ImpactItem(kv.Key.Split(' ')[0], kv.Value.From, kv.Value.To, kv.Value.Major, kv.Value.NoBump, kv.Value.Setups))
            .OrderByDescending(i => i.Major).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
    }
}

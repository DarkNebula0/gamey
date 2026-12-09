using Gamey.Core.Bottles;

namespace Gamey.Core.Games;

/// <summary>The "Library" view of the world: games, and which bottles already belong to them.</summary>
public static class Library
{
    /// <summary>
    /// Bottles of this game: installed for it from the Library (bottle.yml `game:`), or made from one of its setups
    /// (`gamey bottle create --recipe cs2-steam` writes no `game:`, and older bottles may name the game differently).
    /// </summary>
    public static IReadOnlyList<Bottle> BottlesOf(GameDefinition game, IEnumerable<Bottle> all) =>
        all.Where(b => string.Equals(b.Config.Game, game.Id, StringComparison.OrdinalIgnoreCase)
                       || game.Installs.Any(i => string.Equals(i.Recipe, b.Config.Recipe, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>
    /// How one way of getting a game stands: its bottle (if any) and, for a setup on the shared Steam, the Steam app it
    /// starts (-applaunch) and whether Steam already has it downloaded.
    /// </summary>
    public sealed record InstallState(GameInstall Install, Bottle? Bottle, bool UsesSharedSteam, string? SteamAppId, SteamApp? SteamApp)
    {
        public bool InSharedSteam => SteamApp is { Installed: true };
    }

    public static IReadOnlyList<InstallState> InstallStates(GameDefinition game, IReadOnlyList<Bottle> all, string recipesRoot, string? home)
    {
        var apps = home is null ? [] : SteamApps.Installed(home);
        var resolver = new Recipes.RecipeResolver(recipesRoot);
        var list = new List<InstallState>();
        foreach (var i in game.Installs)
        {
            var bottle = all.Where(b => string.Equals(b.Config.Recipe, i.Recipe, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(b => b.Status == BottleStatus.Ready).FirstOrDefault();
            bool steam = false; string? appId = null;
            var file = Path.Combine(recipesRoot, (i.Recipe ?? "") + ".yml");
            if (File.Exists(file))
            {
                var r = resolver.Resolve(File.ReadAllText(file), file);
                steam = r.Features.Any(f => f.Name == SharedSteam.Feature);
                var args = r.Effective.FirstOrDefault(e => e.Path == "launch.arguments")?.Values.Select(v => v.Text).ToList() ?? [];
                appId = steam ? SteamApps.AppIdOf(args) : null;
            }
            list.Add(new InstallState(i, bottle, steam, appId, appId is null ? null : apps.FirstOrDefault(a => a.AppId == appId)));
        }
        return list;
    }

    /// <summary>One plain-language line for the game card.</summary>
    public static string StateOf(GameDefinition game, IEnumerable<Bottle> all, IReadOnlyList<InstallState>? installs = null)
    {
        var mine = BottlesOf(game, all);
        if (mine.Count == 0)
            return installs?.Any(s => s.InSharedSteam) == true ? "In Steam · needs a bottle" : "Not installed";
        if (mine.Any(b => b.Status == BottleStatus.Ready)) return "Ready";
        if (mine.Any(b => b.Status == BottleStatus.NeedsRuntime)) return "Needs Apple's D3DMetal";
        if (mine.Any(b => b.Status == BottleStatus.NeedsEngine)) return "Needs its engine built";
        if (mine.Any(b => b.Status == BottleStatus.NeedsWine)) return "Needs Wine";
        if (mine.Any(b => b.Status == BottleStatus.Failed)) return "Setup failed";
        return "Set up";
    }

    /// <summary>Gets the runtimes a bottle is waiting for (opens the download link, waits for the file, imports it), then finishes setting the bottle up.</summary>
    public static async Task<Bottle> GetRuntimesAsync(BottleService service, string recipesRoot, Bottle bottle, Action<string>? status = null, CancellationToken ct = default)
    {
        var fetcher = new Engines.RuntimeFetcher(service.Home, recipesRoot);
        foreach (var r in fetcher.Missing(bottle.Config.Settings.Runtimes))
            await fetcher.GetAsync(r.Name, r.Version, status, ct).ConfigureAwait(false);
        status?.Invoke("Setting up the bottle…");
        return await service.InitializeAsync(bottle.Slug, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What building this bottle's engine needs on this Mac (empty when the engine is already built). Lines with
    /// <see cref="Engines.Prerequisite.Blocks"/> need the person; the rest Gamey installs during the build.
    /// </summary>
    public static IReadOnlyList<Engines.Prerequisite> EnginePrerequisites(BottleService service, Bottle bottle)
    {
        var resolved = service.ResolveFor(bottle.Slug);
        if (resolved.EngineDefinition is null) return [];
        var built = new Engines.EngineBuilder(service.Home).Status(resolved).Built;
        return new Engines.EngineReadiness(service.Home).Check(resolved.EngineDefinition, built);
    }

    /// <summary>
    /// Builds the Wine engine a bottle is waiting for (with every tool it needs), then finishes setting the bottle up.
    /// Progress counts steps; a cancelled build keeps what is done and continues there next time.
    /// </summary>
    public static async Task<Bottle> BuildEngineAsync(BottleService service, Bottle bottle, IProgress<EngineBuildUpdate>? progress = null, CancellationToken ct = default)
    {
        var resolved = service.ResolveFor(bottle.Slug);
        if (resolved.EngineDefinition is null) throw new BottleException($"'{bottle.Config.Name}' doesn't use a Wine engine Gamey builds.");
        if (EnginePrerequisites(service, bottle).FirstOrDefault(p => p.Blocks) is { } missing)
            throw new BottleException($"Before the engine can be built: {missing.Title}. {missing.Detail}");

        var total = Engines.EngineBuilder.StepCount(resolved);
        var done = 0;
        var step = "";
        var relay = new Engines.SyncProgress<Engines.BuildProgress>(p =>
        {
            switch (p.Event)
            {
                case "start": step = p.Unit; break;
                case "done" or "skip": done = Math.Min(total, done + 1); break;
            }
            progress?.Report(new EngineBuildUpdate(done, total, step, p.Event == "line" ? p.Line : null));
        });
        try { await new Engines.EngineBuilder(service.Home).BuildAsync(resolved, new Engines.BuildOptions(), relay, ct).ConfigureAwait(false); }
        catch (Engines.EngineBuildException ex)
        {
            throw new BottleException($"Building the engine failed: {ex.Message}" + (ex.LogFile is null ? "" : $"\nDetails: {ex.LogFile}"));
        }
        progress?.Report(new EngineBuildUpdate(total, total, "Setting up the bottle", null));
        return await service.InitializeAsync(bottle.Slug, ct).ConfigureAwait(false);
    }

    /// <summary>Makes a bottle for the game with the chosen install (default: the first). Throws BottleException with a plain message.</summary>
    public static async Task<Bottle> InstallAsync(BottleService service, GameDefinition game, string? via, CancellationToken ct = default)
    {
        var install = game.Pick(via) ?? throw new BottleException(
            via is null ? $"'{game.Title}' has no way to install it yet."
                        : $"'{game.Title}' has no install called '{via}'. Choose one of: {string.Join(", ", game.Installs.Select(i => i.Name))}.");
        if (string.IsNullOrWhiteSpace(install.Recipe)) throw new BottleException($"The install '{install.Name}' has no recipe.");

        var baseName = $"{game.Title} ({install.Name})";
        var name = baseName;
        var taken = service.List().Select(b => b.Slug).ToHashSet();
        for (var i = 2; taken.Contains(BottleService.Slugify(name)); i++) name = $"{baseName} {i}";
        return await service.CreateAsync(name, install.Recipe, ct, game.Id).ConfigureAwait(false);
    }
}

/// <summary>How far an engine build is: steps done of all steps, the current step and its latest output line.</summary>
public sealed record EngineBuildUpdate(int Done, int Total, string Step, string? Line)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

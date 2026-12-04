using Gamey.Core.Bottles;

namespace Gamey.Core.Games;

/// <summary>The "Library" view of the world: games, and which bottles already belong to them.</summary>
public static class Library
{
    /// <summary>Bottles that were installed for this game.</summary>
    public static IReadOnlyList<Bottle> BottlesOf(GameDefinition game, IEnumerable<Bottle> all) =>
        all.Where(b => string.Equals(b.Config.Game, game.Id, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>One plain-language line for the game card.</summary>
    public static string StateOf(GameDefinition game, IEnumerable<Bottle> all)
    {
        var mine = BottlesOf(game, all);
        if (mine.Count == 0) return "Not installed";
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

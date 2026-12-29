using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>What the controller switch of a bottle says and can do.</summary>
/// <param name="Always">The recipe itself has controllers on, so there is nothing to switch.</param>
/// <param name="Possible">The recipe, in the version this bottle is on, can have a controller.</param>
/// <param name="EngineReady">Flipping the switch needs no engine build.</param>
public sealed record ControllerState(bool On, bool Always, bool Possible, bool EngineReady);

/// <summary>The controller switch: the <c>gamepad</c> feature as one of a bottle's own.</summary>
public sealed partial class BottleService
{
    public const string Gamepad = "gamepad";

    public ControllerState ControllerOf(string slug)
    {
        var on = Get(slug).Config.Settings.Features.Any(f => f.Name is Gamepad or ControllerHelper.Feature);
        ResolveResult without;
        try { without = ResolveWithController(slug, false); }
        catch (BottleException) { return new(on, false, on, true); }   // a broken recipe: the game page says so
        if (HasSdl(without)) return new(true, true, true, true);
        if (on) return new(true, false, true, HasEngine(without));
        try { return ResolveWithController(slug, true) is var with && HasSdl(with) ? new(false, false, true, HasEngine(with)) : new(false, false, false, false); }
        catch (BottleException) { return new(false, false, false, false); }   // a tested version from before the feature
    }

    /// <summary>The bottle's recipe as it would be with the switch in that position (e.g. to build its engine before anything changes).</summary>
    public ResolveResult ResolveWithController(string slug, bool on)
    {
        var c = Get(slug).Config;
        return ResolveRecipe(RootFor(c), c.Recipe, WithController(c, on), c.DebugTags).Item1;
    }

    /// <summary>The engine of a resolved recipe is there. The same look as at a start: a Wine named by the user counts too.</summary>
    public bool HasEngine(ResolveResult resolved)
    {
        if (resolved.Engine is null || resolved.EngineFingerprint is null) return true;
        var wine = BottleSettings.From(resolved).Wine;
        return _locator.Locate(wine.Program, wine.Version, new EngineStore(Home).WineFor(resolved.Engine, resolved.EngineFingerprint), requireEngine: true) is not null;
    }

    /// <summary>Puts the switch in that position and sets Wine up again when that is needed. The installed game stays.</summary>
    public async Task<Bottle> SetControllerAsync(string slug, bool on, CancellationToken ct = default)
    {
        ResolveWithController(slug, on);   // throws, saves nothing
        var bottle = Get(slug);
        var before = bottle.Config.ExtraFeatures;
        bottle.Config.ExtraFeatures = WithController(bottle.Config, on);
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        RefreshResult r;
        try { r = await RefreshAsync(slug, ct); }
        catch
        {
            bottle.Config.ExtraFeatures = before;   // its settings are still the old ones
            BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
            throw;
        }
        return await SetUpIfNeededAsync(r, ct);
    }

    /// <summary>Off also takes Nokcandu's feature away, which does the same and more.</summary>
    private static List<FeatureUse> WithController(BottleConfig c, bool on)
    {
        if (on && c.ExtraFeatures.Any(f => f.Name is Gamepad or ControllerHelper.Feature)) return c.ExtraFeatures;
        var extras = c.ExtraFeatures.Where(f => f.Name is not (Gamepad or ControllerHelper.Feature)).ToList();
        if (on) extras.Add(new FeatureUse { Name = Gamepad });
        return extras;
    }

    private static bool HasSdl(ResolveResult r) => r.EngineDefinition?.Build.Any(s => s.Arguments.Contains("--with-sdl")) == true;
}

/// <summary>Game controllers this Mac sees right now.</summary>
public static class Controllers
{
    /// <summary>The name of a connected controller, or null. Asks macOS, so not for the UI thread.</summary>
    public static string? Connected()
    {
        var r = Proc.Run("/usr/bin/hidutil", ["list", "--ndjson", "--matching", "[{\"PrimaryUsagePage\":1,\"PrimaryUsage\":5},{\"PrimaryUsagePage\":1,\"PrimaryUsage\":4}]"]);
        return r.Ok ? NameIn(r.Stdout) : null;
    }

    /// <summary>The first game pad (HID usage 5) or joystick (4) in hidutil's list, by the name it gives itself.</summary>
    public static string? NameIn(string ndjson)
    {
        foreach (var line in ndjson.Split('\n'))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var d = doc.RootElement;
                if (!d.TryGetProperty("PrimaryUsagePage", out var page) || page.GetInt32() != 1) continue;
                if (!d.TryGetProperty("PrimaryUsage", out var usage) || usage.GetInt32() is not (4 or 5)) continue;
                return d.TryGetProperty("Product", out var name) && name.GetString() is { Length: > 0 } s ? s : "Controller";
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        }
        return null;
    }
}

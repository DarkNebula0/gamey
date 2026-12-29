namespace Gamey.Core.Bottles;

/// <summary>The performance display switch: Apple's Metal overlay with the frame rate, for every program of a bottle.</summary>
public sealed partial class BottleService
{
    private const string MetalHud = "MTL_HUD_ENABLED", MetalHudWithoutMenuBar = "MTL_HUD_DISABLE_MENU_BAR";

    /// <summary>What the user chose, or else what the recipe says.</summary>
    public static bool ShowsPerformance(BottleConfig config) =>
        config.PerformanceDisplay ?? (config.Settings.Environment.TryGetValue(MetalHud, out var on) && on == "1");

    /// <summary>Applies from the next start; nothing has to be set up again.</summary>
    public void SetPerformanceDisplay(string slug, bool on)
    {
        var bottle = Get(slug);
        bottle.Config.PerformanceDisplay = on;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
    }

    private static void ApplyPerformanceDisplay(Dictionary<string, string> env, bool? chosen)
    {
        if (chosen is not { } on) return;
        foreach (var key in (string[])[MetalHud, MetalHudWithoutMenuBar])
            if (on) env[key] = "1"; else env.Remove(key);
    }
}

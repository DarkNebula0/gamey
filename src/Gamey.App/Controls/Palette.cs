using Avalonia.Media;

namespace Gamey.App.Controls;

/// <summary>The colours of a page's background picture and of a game's tile.</summary>
public sealed record Palette(Color Tile, Color Main, Color Glow, Color Ground)
{
    private static Palette Of(string tile, string main, string glow, string ground) => new(Color.Parse(tile), Color.Parse(main), Color.Parse(glow), Color.Parse(ground));

    public static readonly Palette Updates = Of("#24676b", "#235e63", "#8fd0a8", "#10191c");
    public static readonly Palette Games = Of("#33508a", "#33508a", "#a08be0", "#14141f");
    public static readonly Palette Steam = Of("#24567f", "#1f4f7d", "#5fb0d8", "#0f1722");
    public static readonly Palette Settings = Of("#4a3f86", "#4a3f86", "#b58ad0", "#17141f");
    public static readonly Palette Setup = Of("#5a3f9e", "#5a3f9e", "#f0a06a", "#181326");

    /// <summary>Colours picked for the games Gamey knows; every other game gets one of the sets below, always the same one.</summary>
    private static readonly Dictionary<string, Palette> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["endfield"] = Of("#3f6ea8", "#2f5f96", "#c9a227", "#12181f"),
        ["overwatch"] = Of("#b8570f", "#7d3a4e", "#e08a35", "#1c141d"),
        ["dmc5"] = Of("#a63a48", "#8a2735", "#4b5f8f", "#1a1115"),
        ["cs2"] = Of("#8f6a24", "#8a6420", "#3f6f8f", "#19160f"),
        ["hogwarts-legacy"] = Of("#7650ab", "#4f3a80", "#b98a3c", "#15121d"),
        ["petitplanet"] = Of("#2c7d5f", "#2c7d68", "#d98fa6", "#101b19"),
        ["pragmata"] = Of("#2f7488", "#33697c", "#8fb4c4", "#10181c"),
        ["tmnf"] = Of("#4c7a2c", "#3f7a35", "#5fa3d0", "#121a12"),
    };

    private static readonly Palette[] Others =
    [
        Of("#3f6ea8", "#2f5f96", "#7fb0d8", "#12181f"), Of("#a63a48", "#8a2735", "#d98a5f", "#1a1115"), Of("#2c7d5f", "#2c7d68", "#c9b25a", "#101b19"),
        Of("#7650ab", "#4f3a80", "#c987b8", "#15121d"), Of("#8a5a2a", "#7a4d22", "#e0a45a", "#1a140f"), Of("#2f7488", "#33697c", "#8fb4c4", "#10181c"),
        Of("#9a4380", "#7a3568", "#e09a7a", "#1b111a"), Of("#4c7a2c", "#3f6a35", "#d0c060", "#121a12"), Of("#5b62b0", "#3f4690", "#a8a0e8", "#13131f"),
        Of("#5c677a", "#46526a", "#a9b8cc", "#13161b"),
    ];

    public static Palette For(string game) => Known.TryGetValue(game, out var p) ? p : Others[(int)(game.ToLowerInvariant().Aggregate(17u, (h, c) => h * 31 + c) % Others.Length)];
}

/// <summary>Text colours with a meaning.</summary>
public static class Ink
{
    public static readonly IBrush Good = Brush.Parse("#9deeb4"), Wait = Brush.Parse("#ffcf87"), New = Brush.Parse("#a9d2ff"), Quiet = Brush.Parse("#d1ffffff"), Plain = Brushes.White,
        Dark = Brush.Parse("#17141f"), Accent = Brush.Parse("#c3bcff"), Faint = Brush.Parse("#2effffff");
}

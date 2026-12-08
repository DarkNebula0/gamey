namespace Gamey.Core.Recipes;

/// <summary>Commented starter files for "New recipe".</summary>
public static class RecipeTemplates
{
    /// <summary>Turns "My Cool Game!" into "my-cool-game" for use as a file name.</summary>
    public static string FileNameFor(string title)
    {
        var chars = title.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "new-recipe" : slug;
    }

    public static string NewRecipe(string title) => $"""
        # ─────────────────────────────────────────────────────────────
        #  {title}
        #  What this setup is for, in a line or two. Lines starting with # are notes for people.
        #  Use:  gamey bottle create <name> --recipe <this file's name>
        # ─────────────────────────────────────────────────────────────
        name: {title}
        description: What this setup is for.
        author: You
        kind: recipe

        # The Wine to build and run with, and the game's own program (features such as
        # game-mode and raw-mouse use it). Delete both if you use a plain Wine.
        # engine: cx-wine-26.3
        # game_program: MyGame.exe

        # Ready-made behaviours to build on (delete what you don't need).
        # uses:
        #   - feature: metal
        #     options:
        #       - hud
        #   - feature: rosetta-compat
        #   - feature: raw-mouse
        #   - feature: game-mode

        # Settings handed to the game when it starts.
        # environment:
        #   MTL_HUD_ENABLED: "1"

        # What starts when you press Play.
        # launch:
        #   program: C:\Program Files (x86)\Steam\steam.exe
        #   arguments: [-applaunch, "12345"]
        """.Replace("\r\n", "\n") + "\n";
}

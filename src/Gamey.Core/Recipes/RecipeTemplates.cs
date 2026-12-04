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
        # Describe your setup in plain words. Lines starting with # are notes for people.
        name: {title}
        description: What this setup is for.
        kind: recipe

        # Build on other recipes or runtimes (delete what you don't need).
        # uses:
        #   - recipe: overwatch-base
        #   - runtime: d3dmetal
        #     version: "3.0"
        #     options:
        #       - slim

        # Settings handed to the game when it starts.
        # environment:
        #   MTL_HUD_ENABLED: "1"

        # What starts when you press Play.
        # launch:
        #   program: C:\Program Files (x86)\Steam\steam.exe
        #   arguments: -applaunch 12345
        """.Replace("\r\n", "\n") + "\n";
}

using Xunit;

namespace Gamey.Core.Tests;

/// <summary>Recipes are the whole recipe: no scripts or sources lying next to them.</summary>
public class SelfContainedRecipesTests
{
    private static readonly string[] SourceExt = [".sh", ".c", ".swift", ".py", ".ps1", ".bat"];
    private static readonly string[] Allowed = [".yml", ".png", ".jpg", ".jpeg", ".webp", ".gif"];

    [Fact]
    public void The_recipes_folder_holds_only_recipes_and_icons()
    {
        var root = TestPaths.RecipesRoot();
        var stray = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !Allowed.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Select(f => Path.GetRelativePath(root, f)).ToList();
        Assert.True(stray.Count == 0, "Loose files next to recipes: " + string.Join(", ", stray));
    }

    [Fact]
    public void No_recipe_points_at_a_script_or_source_file()
    {
        var root = TestPaths.RecipesRoot();
        var bad = new List<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*.yml", SearchOption.AllDirectories))
            foreach (var line in File.ReadLines(f))
            {
                var t = line.Trim().TrimStart('-', ' ');
                foreach (var key in new[] { "run:", "program:", "driver:", "script:" })
                    if (t.StartsWith(key) && t[key.Length..].Split('#')[0].Trim().Trim('"', '\'') is { Length: > 0 } v
                        && !v.StartsWith("{") && !v.Contains(' ')
                        && (key != "run:" || SourceExt.Contains(Path.GetExtension(v).ToLowerInvariant()))   // build steps may run tools like ./configure
                        && Gamey.Core.Recipes.RecipeResolver.LooksLikeFilePath(v))
                        bad.Add($"{Path.GetFileName(f)}: {t}");
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}

using System.Text.RegularExpressions;
using Gamey.Core.Recipes;

namespace Gamey.Core.Language;

/// <summary>
/// Where the cursor is in a recipe file, worked out from indentation only, so it also works while the YAML is half typed and
/// wouldn't parse. <see cref="Place"/> uses the place names of <see cref="KeyHints.Allowed"/> ("@feature", "uses", "wine", …).
/// </summary>
public sealed class YamlContext
{
    /// <summary>The kind of the file (`kind:` at the top level; recipe when missing).</summary>
    public string Kind { get; init; } = KeyHints.Recipe;
    /// <summary>The keys of the mappings around the cursor, outermost first. Empty at the top level.</summary>
    public IReadOnlyList<string> Parents { get; init; } = [];
    /// <summary>What the cursor is on.</summary>
    public CursorRole Role { get; init; }
    /// <summary>For <see cref="CursorRole.Value"/>: the key whose value is typed.</summary>
    public string? Key { get; init; }
    /// <summary>The text typed so far (key, value or list item) up to the cursor.</summary>
    public string Typed { get; init; } = "";
    /// <summary>Column (0-based) where <see cref="Typed"/> starts on the cursor's line.</summary>
    public int TypedStart { get; init; }
    /// <summary>Keys already present in the mapping the cursor is in.</summary>
    public IReadOnlyList<string> Siblings { get; init; } = [];
    /// <summary>Single-line values of that mapping; for a list item, of the mapping holding the list (e.g. `feature:` next to `options:`).</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    /// <summary>The <see cref="KeyHints.Allowed"/> place of the mapping the cursor is in (null for free-form maps like environment).</summary>
    public string? Place => PlaceOf(Kind, Parents);

    /// <summary>The dotted path for <see cref="KeyHints.HelpFor"/> (e.g. "wine.sync").</summary>
    public static string HelpPath(IReadOnlyList<string> parents, string key) => parents.Count == 0 ? key : $"{parents[^1]}.{key}";

    // indent, optional "- ", key, ':' and the rest
    private static readonly Regex KeyLine = new(@"^(?<indent> *)(?<dash>- +)?(?<key>[A-Za-z_][A-Za-z0-9_\-.]*|""[^""]*""|'[^']*') *:(?: +(?<value>.*))? *$");
    private static readonly Regex DashLine = new(@"^(?<indent> *)- *(?<value>.*)$");

    /// <summary>A line's structure: the column of its dash (-1 without one) and of its key (-1 without one).</summary>
    private readonly record struct Shape(int Dash, int KeyCol, string? Key, string Value);

    private static Shape? ShapeOf(string line)
    {
        if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) return null;
        var m = KeyLine.Match(line);
        if (m.Success)
        {
            var dash = m.Groups["dash"].Success ? m.Groups["indent"].Length : -1;
            return new Shape(dash, m.Groups["indent"].Length + m.Groups["dash"].Length, Unquote(m.Groups["key"].Value), m.Groups["value"].Value.Trim());
        }
        var d = DashLine.Match(line);
        if (d.Success) return new Shape(d.Groups["indent"].Length, -1, null, d.Groups["value"].Value.Trim());
        return new Shape(-1, -1, null, line.Trim());
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    /// <summary>Works out the context at a 0-based line and column of <paramref name="text"/>.</summary>
    public static YamlContext At(string text, int line, int column)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        line = Math.Clamp(line, 0, lines.Length - 1);
        var current = lines[line];
        column = Math.Clamp(column, 0, current.Length);
        var before = current[..column];
        var kind = KindOf(lines);

        // The cursor's own line, up to the cursor.
        var valueM = Regex.Match(before, @"^(?<indent> *)(?<dash>- +)?(?<key>[A-Za-z_][A-Za-z0-9_\-]*) *: *(?<value>[^#]*)$");
        var dashM = Regex.Match(before, @"^(?<indent> *)- *(?<value>[^:#]*)$");
        var keyM = Regex.Match(before, @"^(?<indent> *)(?<key>[A-Za-z_][A-Za-z0-9_\-]*)?$");

        CursorRole role; string? key = null; string typed; int start; int dashCol = -1; int keyCol;
        if (valueM.Success)
        {
            role = CursorRole.Value;
            key = valueM.Groups["key"].Value;
            typed = valueM.Groups["value"].Value.TrimStart('"', '\'');
            if (valueM.Groups["dash"].Success) dashCol = valueM.Groups["indent"].Length;
            keyCol = valueM.Groups["indent"].Length + valueM.Groups["dash"].Length;
        }
        else if (dashM.Success)
        {
            role = CursorRole.ListItem;   // decided below: a plain list value, or the first key of a new mapping item
            typed = dashM.Groups["value"].Value.TrimStart('"', '\'');
            dashCol = dashM.Groups["indent"].Length;
            keyCol = dashCol + 2;
        }
        else if (keyM.Success)
        {
            role = CursorRole.Key;
            typed = keyM.Groups["key"].Value;
            keyCol = keyM.Groups["indent"].Length;
        }
        else return new YamlContext { Kind = kind, Role = CursorRole.None };
        start = column - typed.Length;

        var (parents, parentLine) = ParentsOf(lines, line, dashCol >= 0 ? dashCol : keyCol);

        if (role == CursorRole.ListItem && parents.Count > 0 && ListOfMappings(kind, parents)) role = CursorRole.Key;

        IReadOnlyList<string> siblings; IReadOnlyDictionary<string, string> values;
        if (role == CursorRole.ListItem && parentLine >= 0)
        {
            // values next to the list's own key: `- feature: metal` / `  options:` / `    - h|`
            var holder = ShapeOf(lines[parentLine])!.Value;
            (siblings, values) = SiblingsOf(lines, parentLine, holder.KeyCol, holder.Dash >= 0);
        }
        else (siblings, values) = SiblingsOf(lines, line, dashCol >= 0 ? dashCol + 2 : keyCol, dashCol >= 0);

        return new YamlContext
        {
            Kind = kind, Parents = parents, Role = role, Key = key, Typed = typed, TypedStart = start,
            Siblings = siblings.Where(s => role != CursorRole.Key || s != typed).ToList(), Values = values,
        };
    }

    /// <summary>The keys that hold a line whose content starts at <paramref name="col"/>, and the line of the innermost one.</summary>
    private static (List<string>, int) ParentsOf(string[] lines, int line, int col)
    {
        var steps = new List<string>();
        var limit = col;
        var innermost = -1;
        for (var i = line - 1; i >= 0 && limit > 0; i--)
        {
            if (ShapeOf(lines[i]) is not { } s) continue;
            if (Indent(lines[i]) >= limit) continue;
            if (s.KeyCol >= 0 && s.KeyCol < limit)
            {
                steps.Insert(0, s.Key!);
                if (innermost < 0) innermost = i;
                limit = s.Dash >= 0 ? s.Dash : s.KeyCol;
            }
            else if (s.Dash >= 0 && s.Dash < limit) limit = s.Dash;   // the list item we are in
        }
        return (steps, innermost);
    }

    /// <summary>Keys and one-line values of the mapping whose keys start at <paramref name="col"/> and that contains <paramref name="line"/>.</summary>
    private static (List<string>, Dictionary<string, string>) SiblingsOf(string[] lines, int line, int col, bool lineStartsItem)
    {
        var keys = new List<string>();
        var values = new Dictionary<string, string>();
        void Take(Shape s)
        {
            if (s.KeyCol != col || s.Key is null) return;
            keys.Add(s.Key);
            if (s.Value.Length > 0 && s.Value[0] is not ('|' or '>')) values[s.Key] = Unquote(StripComment(s.Value));
        }
        if (ShapeOf(lines[line]) is { } own) Take(own);
        if (!lineStartsItem)
            for (var i = line - 1; i >= 0; i--)
            {
                if (ShapeOf(lines[i]) is not { } s) continue;
                if (s.Dash >= 0 && s.Dash + 2 == col) { Take(s); break; }   // the first key of our item
                if (Indent(lines[i]) < col) break;
                Take(s);
            }
        for (var i = line + 1; i < lines.Length; i++)
        {
            if (ShapeOf(lines[i]) is not { } s) continue;
            if (Indent(lines[i]) < col) break;   // also the next item's dash (`- `) one level out
            Take(s);
        }
        return (keys, values);
    }

    /// <summary>The kind written at the top level.</summary>
    public static string KindOf(IEnumerable<string> lines)
    {
        foreach (var l in lines)
        {
            var m = Regex.Match(l, @"^kind: *([A-Za-z]+)");
            if (m.Success) return m.Groups[1].Value;
        }
        return KeyHints.Recipe;
    }

    /// <summary>Lists whose items are mappings (`- feature: x`), as opposed to lists of plain values (`- hud`).</summary>
    public static bool ListOfMappings(string kind, IReadOnlyList<string> parents) => PlaceOf(kind, parents) is { } p && !p.StartsWith('@')
        && p is "uses" or "step" or "native" or "wine-dll" or "patch-ref" or "game-install" or "test-check" or "test-arm" or "test-metric" or "build-step" or "dependency"
        && parents[^1] is not ("options" or "arguments");

    /// <summary>The <see cref="KeyHints.Allowed"/> place of the mapping reached through <paramref name="parents"/>, or null.</summary>
    public static string? PlaceOf(string kind, IReadOnlyList<string> parents)
    {
        if (parents.Count == 0) return "@" + kind;
        var k = parents;
        var n = k.Count;
        switch (kind)
        {
            case KeyHints.Feature when n == 2 && k[0] == "options": return "feature-option";
            case KeyHints.Feature when n == 3 && k[0] is "options" or "debug" && k[2] == "launch": return "launch";
            case KeyHints.Feature when n == 2 && k[0] == "debug": return "debug-tag";
            case KeyHints.Feature when n == 1 && k[0] == "native": return "native";
            case KeyHints.Feature when n == 1 && k[0] == "wine_dlls": return "wine-dll";
            case KeyHints.Feature when n == 1 && k[0] == "patches": return "patch-ref";
            case KeyHints.Recipe when n == 1 && k[0] == "shader_warmup": return "shader-warmup";
            case KeyHints.Patch: return n == 1 && k[0] == "source" ? "patch-source" : null;
            case KeyHints.Game: return n == 1 && k[0] == "installs" ? "game-install" : null;
            case KeyHints.Lock: return null;
            case KeyHints.Test:
                return n == 1 ? k[0] switch { "checks" => "test-check", "input" => "test-input", "arms" => "test-arm", "metrics" => "test-metric", _ => null } : null;
            case KeyHints.Engine:
                if (n == 1) return k[0] switch { "base" => "engine-base", "build" => "build-step", "dependencies" => "dependency", _ => null };
                return n == 2 && k[0] == "dependencies" && k[1] == "steps" ? "build-step" : null;
            case KeyHints.Runtime:
                if (n == 2 && k[0] == "versions") return "version";
                if (n == 3 && k[0] == "versions" && k[2] == "download") return "download";
                return n == 4 && k[0] == "versions" && k[2] == "options" ? "option" : null;
        }
        if (kind is not (KeyHints.Recipe or KeyHints.Feature)) return null;
        if (n == 1) return k[0] switch { "uses" => "uses", "wine" => "wine", "launch" => "launch", "scripts" => "scripts", "setup" => "step", _ => null };
        return n == 2 && k[0] == "setup" && k[1] == "download" ? "download-step" : null;
    }

    private static string Unquote(string s) => s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '\'' && s[^1] == '\'') ? s[1..^1] : s;

    private static string StripComment(string v)
    {
        if (v.StartsWith('"') || v.StartsWith('\'')) return v;
        var i = v.IndexOf(" #", StringComparison.Ordinal);
        return (i >= 0 ? v[..i] : v).Trim();
    }
}

public enum CursorRole { None, Key, Value, ListItem }

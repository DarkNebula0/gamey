using Gamey.Core.Recipes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Language;

/// <summary>What the code in a block is, which decides how it is checked.</summary>
public enum BlockLanguage
{
    /// <summary>A Mac library (`native[].source`), built with Xcode's clang.</summary>
    MacC,
    /// <summary>A Windows program (`program:` of a test, or a `native:` entry with `output: exe`), built with mingw.</summary>
    WindowsC,
    /// <summary>A Mac test driver (`driver:` of a test), built with swiftc.</summary>
    Swift,
    /// <summary>An engine build step (`script:`), run with /bin/sh -e … (checked with bash -n).</summary>
    Shell,
    /// <summary>A patch (`source.diff:`).</summary>
    Diff,
}

/// <summary>
/// Code written inside a recipe as a multi-line block (`key: |`). <see cref="FirstLine"/> is the 1-based line of the
/// document where the code's first line is, and <see cref="Indent"/> the columns the block is indented by, so a
/// compiler's "line 3, column 5" becomes document line FirstLine+2, column Indent+5.
/// </summary>
public sealed record EmbeddedBlock(BlockLanguage Language, string Key, string Code, int FirstLine, int Indent, int KeyLine, string? Arch = null, IReadOnlyList<string>? Libraries = null)
{
    public int LastLine => FirstLine + Code.TrimEnd('\n').Split('\n').Length - 1;
}

public static class EmbeddedBlocks
{
    /// <summary>The code blocks of a recipe file, by its kind. A file that doesn't parse has none.</summary>
    public static IReadOnlyList<EmbeddedBlock> Find(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        YamlMappingNode root;
        try
        {
            var ys = new YamlStream();
            ys.Load(new StringReader(text));
            if (ys.Documents.Count == 0 || ys.Documents[0].RootNode is not YamlMappingNode r) return [];
            root = r;
        }
        catch (YamlException) { return []; }

        var kind = YamlContext.KindOf(lines);
        var found = new List<EmbeddedBlock>();
        void Add(YamlMappingNode? m, string key, BlockLanguage lang, string? arch = null, IReadOnlyList<string>? libs = null)
        {
            if (m is null || Child(m, key) is not YamlScalarNode { Value: { } code } s) return;
            if (s.Style is not (ScalarStyle.Literal or ScalarStyle.Folded)) return;
            var keyNode = m.Children.Keys.First(k => k is YamlScalarNode { Value: var v } && v == key);
            var keyLine = (int)keyNode.Start.Line;
            // the code starts on the line after `key: |`; find its indentation in the raw text
            var first = keyLine + 1;
            var indent = 0;
            for (var i = keyLine; i < lines.Length; i++)   // lines[i] is document line i+1
                if (lines[i].Trim().Length > 0) { indent = lines[i].Length - lines[i].TrimStart(' ').Length; break; }
            found.Add(new EmbeddedBlock(lang, key, code, first, indent, keyLine, arch, libs));
        }

        switch (kind)
        {
            case KeyHints.Feature:
                if (Child(root, "native") is YamlSequenceNode natives)
                    foreach (var n in natives.Children.OfType<YamlMappingNode>())
                        Add(n, "source", Scalar(n, "output") == "exe" ? BlockLanguage.WindowsC : BlockLanguage.MacC, Scalar(n, "arch") ?? "x86_64");   // output: exe is a Windows program
                break;
            case KeyHints.Test:
                var libs = Child(root, "libraries") is YamlSequenceNode l ? l.Children.OfType<YamlScalarNode>().Select(x => x.Value ?? "").ToList() : [];
                Add(root, "program", BlockLanguage.WindowsC, libs: libs);
                Add(root, "driver", BlockLanguage.Swift);
                break;
            case KeyHints.Engine:
                if (Child(root, "build") is YamlSequenceNode build)
                    foreach (var s in build.Children.OfType<YamlMappingNode>()) Add(s, "script", BlockLanguage.Shell);
                if (Child(root, "dependencies") is YamlSequenceNode deps)
                    foreach (var d in deps.Children.OfType<YamlMappingNode>())
                        if (Child(d, "steps") is YamlSequenceNode steps)
                            foreach (var s in steps.Children.OfType<YamlMappingNode>()) Add(s, "script", BlockLanguage.Shell);
                break;
            case KeyHints.Patch:
                Add(Child(root, "source") as YamlMappingNode, "diff", BlockLanguage.Diff);
                break;
        }
        return found;
    }

    private static YamlNode? Child(YamlMappingNode m, string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : null;
    private static string? Scalar(YamlMappingNode m, string key) => (Child(m, key) as YamlScalarNode)?.Value;
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Language;

/// <summary>
/// Compiles the code written inside recipes (without running it) and reports the compiler's errors on the lines of the
/// recipe they belong to. Uses the same tools Gamey builds with: Xcode's clang and swiftc, the mingw compiler of the
/// engine toolchain, bash (and shellcheck when installed). Results are kept by the hash of the code, so an unchanged
/// block is not compiled again.
/// </summary>
public sealed class ScriptChecker(string workDir, Func<string?> findMingw)
{
    /// <summary>A finding inside a block: line and column counted from 1 within the code (0 = the block as a whole / no column).</summary>
    public sealed record Finding(Severity Severity, string Message, int Line, int Column = 0, string? Hint = null);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Finding>> _cache = new();

    /// <summary>Every block of <paramref name="text"/>, checked, on the document's lines.</summary>
    public async Task<IReadOnlyList<EditorDiagnostic>> CheckAsync(string text, CancellationToken ct)
    {
        var all = new List<EditorDiagnostic>();
        foreach (var block in EmbeddedBlocks.Find(text))
        {
            ct.ThrowIfCancellationRequested();
            var key = Hash($"{block.Language}\n{block.Arch}\n{string.Join(',', block.Libraries ?? [])}\n{block.Code}");
            if (!_cache.TryGetValue(key, out var inBlock))
            {
                inBlock = await CheckBlockAsync(block, key, ct).ConfigureAwait(false);
                _cache[key] = inBlock;
            }
            // lines of the block → lines of the document (the cache holds block-relative lines)
            var source = block.Language switch
            {
                BlockLanguage.MacC => "clang", BlockLanguage.WindowsC => "mingw", BlockLanguage.Swift => "swiftc",
                BlockLanguage.Shell => "bash", _ => "patch",
            };
            foreach (var f in inBlock)
            {
                if (f.Line <= 0) { all.Add(new EditorDiagnostic(f.Severity, f.Message, block.KeyLine - 1, 0, -1, source, f.Hint)); continue; }
                var line = block.FirstLine + f.Line - 2;   // both 1-based → 0-based document line
                var col = f.Column > 0 ? block.Indent + f.Column - 1 : block.Indent;
                all.Add(new EditorDiagnostic(f.Severity, f.Message, line, col, f.Column > 0 ? col + 1 : -1, source, f.Hint));
            }
        }
        return all;
    }

    /// <summary>Findings with lines counted from the block's first line (1), or 0 for "the block as a whole".</summary>
    private async Task<IReadOnlyList<Finding>> CheckBlockAsync(EmbeddedBlock block, string key, CancellationToken ct)
    {
        Directory.CreateDirectory(workDir);
        switch (block.Language)
        {
            case BlockLanguage.Diff:
                return CheckDiff(block.Code);
            case BlockLanguage.MacC:
            {
                var src = Path.Combine(workDir, $"{key[..16]}.c");
                await File.WriteAllTextAsync(src, block.Code, ct).ConfigureAwait(false);
                var r = await Proc.RunAsync("/usr/bin/xcrun", ["clang", "-arch", block.Arch ?? "x86_64", "-fsyntax-only", "-Wall", src], ct: ct).ConfigureAwait(false);
                return Missing(r, "Xcode's command line tools are needed to check this C code.", "Install them:  xcode-select --install")
                    ?? ParseCompiler(r.Stderr + r.Stdout, src);
            }
            case BlockLanguage.WindowsC:
            {
                if (findMingw() is not { } cc)
                    return [new Finding(Severity.Info, "The Windows C compiler (mingw) isn't installed, so this program can't be checked yet.", 0, 0,
                        "Install it once:  gamey engine prepare cx-wine-26.3")];
                var src = Path.Combine(workDir, $"{key[..16]}.c");
                await File.WriteAllTextAsync(src, block.Code, ct).ConfigureAwait(false);
                var r = await Proc.RunAsync(cc, ["-fsyntax-only", "-Wall", src], ct: ct).ConfigureAwait(false);
                return ParseCompiler(r.Stderr + r.Stdout, src);
            }
            case BlockLanguage.Swift:
            {
                var src = Path.Combine(workDir, $"{key[..16]}.swift");
                await File.WriteAllTextAsync(src, block.Code, ct).ConfigureAwait(false);
                var r = await Proc.RunAsync("/usr/bin/xcrun", ["swiftc", "-typecheck", src], ct: ct).ConfigureAwait(false);
                return Missing(r, "Xcode's command line tools are needed to check this Swift code.", "Install them:  xcode-select --install")
                    ?? ParseCompiler(r.Stderr + r.Stdout, src);
            }
            case BlockLanguage.Shell:
            {
                var src = Path.Combine(workDir, $"{key[..16]}.sh");
                await File.WriteAllTextAsync(src, block.Code, ct).ConfigureAwait(false);
                var list = new List<Finding>();
                var r = await Proc.RunAsync("/bin/bash", ["-n", src], ct: ct).ConfigureAwait(false);
                foreach (Match m in BashError.Matches(r.Stderr))
                    list.Add(new Finding(Severity.Error, m.Groups["msg"].Value.Trim(), int.Parse(m.Groups["line"].Value)));
                if (FindOnPath("shellcheck") is { } sc)
                {
                    // SC1083: {source} and friends are Gamey's words, filled in before the script runs.
                    var s = await Proc.RunAsync(sc, ["-f", "gcc", "-s", "bash", "-e", "SC1083,SC2154", src], ct: ct).ConfigureAwait(false);
                    list.AddRange(ParseCompiler(s.Stdout, src));
                }
                return list;
            }
        }
        return [];
    }

    private static readonly Regex CompilerLine = new(@"^(?<file>[^\n:]+):(?<line>\d+):(?<col>\d+): (?<sev>fatal error|error|warning|note): (?<msg>[^\n]*)$", RegexOptions.Multiline);
    private static readonly Regex BashError = new(@"^[^\n:]+: line (?<line>\d+): (?<msg>[^\n]*)$", RegexOptions.Multiline);

    /// <summary>clang, swiftc and shellcheck -f gcc all write "file:line:col: error: message".</summary>
    public static IReadOnlyList<Finding> ParseCompiler(string output, string src)
    {
        var list = new List<Finding>();
        var name = Path.GetFileName(src);
        foreach (Match m in CompilerLine.Matches(output))
        {
            if (Path.GetFileName(m.Groups["file"].Value) != name) continue;   // errors inside system headers are reported where they are included
            var sev = m.Groups["sev"].Value switch { "warning" => Severity.Warning, "note" => Severity.Info, _ => Severity.Error };
            if (sev == Severity.Info) continue;
            list.Add(new Finding(sev, m.Groups["msg"].Value.Trim(), int.Parse(m.Groups["line"].Value), int.Parse(m.Groups["col"].Value)));
        }
        if (list.Count == 0 && output.Contains("error", StringComparison.OrdinalIgnoreCase) && !CompilerLine.IsMatch(output))
            list.Add(new Finding(Severity.Error, "The compiler reported a problem: " + output.Trim().Split('\n')[0], 0));
        return list;
    }

    private static IReadOnlyList<Finding>? Missing(ProcResult r, string what, string hint) =>
        r.ExitCode != 0 && (r.Stderr.Contains("xcrun: error") || r.Stderr.Contains("active developer path"))
            ? [new Finding(Severity.Info, what, 0, 0, hint)] : null;

    /// <summary>
    /// A unified diff as GNU patch reads it: every hunk header's line counts must match the lines that follow, and every
    /// line inside a hunk starts with ' ', '-' or '+'. Hand edits break this most often (a removed line, a trimmed space).
    /// </summary>
    public static IReadOnlyList<Finding> CheckDiff(string diff)
    {
        var list = new List<Finding>();
        var lines = diff.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        var header = new Regex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
        var hunks = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var m = header.Match(lines[i]);
            if (!m.Success) continue;
            hunks++;
            var wantOld = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;
            var wantNew = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 1;
            int old = 0, @new = 0, j = i + 1;
            for (; j < lines.Length && (old < wantOld || @new < wantNew); j++)
            {
                var l = lines[j];
                if (l.StartsWith('\\')) continue;   // "\ No newline at end of file"
                var c = l.Length == 0 ? ' ' : l[0];   // an empty line is a context line whose space was trimmed
                if (c == ' ') { old++; @new++; }
                else if (c == '-') old++;
                else if (c == '+') @new++;
                else
                {
                    list.Add(new Finding(Severity.Error, "This line is inside a hunk but doesn't start with a space, '-' or '+'.", j + 1, 0,
                        "Inside a hunk, unchanged lines start with a space, removed lines with '-', added lines with '+'."));
                    break;
                }
            }
            if (old != wantOld || @new != wantNew)
                list.Add(new Finding(Severity.Error,
                    $"The hunk header says {wantOld} old and {wantNew} new lines, but {old} old and {@new} new follow.", i + 1, 0,
                    "Make the patch again with  gamey patch export  instead of editing it by hand, or fix the numbers after the -/+ signs."));
            if (j < lines.Length && j > i && lines[j].Length > 0 && lines[j][0] is ' ' or '-' or '+' && !lines[j].StartsWith("--- ") && !lines[j].StartsWith("+++ ") && !header.IsMatch(lines[j]))
                list.Add(new Finding(Severity.Warning, "More lines follow than the hunk header counts; they are not part of the patch.", j + 1));
        }
        if (hunks == 0) list.Add(new Finding(Severity.Error, "This doesn't look like a patch: there is no hunk (a line starting with @@).", 0, 0,
            "Write the patch with  gamey patch export , or paste the output of  git diff ."));
        return list;
    }

    private static string? FindOnPath(string tool)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                     .Concat(["/opt/homebrew/bin", "/usr/local/bin"]))
        {
            var p = Path.Combine(dir, tool);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}

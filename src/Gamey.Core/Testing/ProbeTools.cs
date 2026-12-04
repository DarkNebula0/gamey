using System.Security.Cryptography;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Testing;

/// <summary>Builds a test's programs from source the first time they are needed, and again when the source changes.</summary>
public sealed class ProbeTools(string home)
{
    private string ToolsDir => Path.Combine(home, "tools", "tests");

    public string? FindMingw()
    {
        var toolchains = Path.Combine(home, "toolchains");
        if (Directory.Exists(toolchains))
            foreach (var d in Directory.GetDirectories(toolchains, "llvm-mingw-*"))
            {
                var c = Path.Combine(d, "bin", "x86_64-w64-mingw32-clang");
                if (File.Exists(c)) return c;
            }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var c = Path.Combine(dir, "x86_64-w64-mingw32-clang");
            if (File.Exists(c)) return c;
        }
        return null;
    }

    private static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

    /// <summary>The source lives in the recipe; it is written next to the build so the compiler can read it. The name holds a hash of the text, so an edit rebuilds.</summary>
    public string ExePath(string id, string source, string ext) => Path.Combine(ToolsDir, $"{id}-{ShortHash(source)}{ext}");

    public async Task<string> EnsureProgramAsync(TestDefinition def, CancellationToken ct)
    {
        var exe = ExePath(def.Id + "-program", def.Program!, ".exe");
        if (File.Exists(exe)) return exe;
        var cc = FindMingw() ?? throw new BottleException("The test program needs the mingw compiler. Run:  gamey engine prepare cx-wine-26.3");
        Directory.CreateDirectory(ToolsDir);
        var src = Path.ChangeExtension(exe, ".c");
        await File.WriteAllTextAsync(src, def.Program!, ct).ConfigureAwait(false);
        var args = new List<string> { "-O2", "-Wall", "-o", exe, src };
        foreach (var lib in def.Libraries) args.Add("-l" + lib);
        var r = await Proc.RunAsync(cc, args, ct: ct).ConfigureAwait(false);
        if (r.ExitCode != 0 || !File.Exists(exe)) throw new BottleException($"Could not build {Path.GetFileName(src)}:\n{r.Stderr}{r.Stdout}");
        return exe;
    }

    public async Task<string> EnsureDriverAsync(TestDefinition def, CancellationToken ct)
    {
        var exe = ExePath(def.Id + "-driver", def.Driver!, "");
        if (File.Exists(exe)) return exe;
        Directory.CreateDirectory(ToolsDir);
        var src = exe + ".swift";
        await File.WriteAllTextAsync(src, def.Driver!, ct).ConfigureAwait(false);
        var r = await Proc.RunAsync("/usr/bin/xcrun", ["swiftc", "-O", "-o", exe, src], ct: ct).ConfigureAwait(false);
        if (r.ExitCode != 0 || !File.Exists(exe)) throw new BottleException($"Could not build {Path.GetFileName(src)} (needs Xcode's command line tools):\n{r.Stderr}{r.Stdout}");
        return exe;
    }
}

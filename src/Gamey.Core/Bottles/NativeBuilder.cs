using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>
/// Builds the Mac libraries features carry as source (`native:`) with Xcode's compiler, into
/// &lt;home&gt;/tools/native/&lt;name&gt;-&lt;fingerprint&gt;.dylib. The file name holds the fingerprint of the source and build
/// settings, so an edit builds a new file and equal inputs share one; a file that exists is never rebuilt.
/// </summary>
public sealed class NativeBuilder(string home)
{
    public string Dir => Path.Combine(home, "tools", "native");

    public string PathFor(string name, string sha256) => Path.Combine(Dir, $"{name}-{sha256[..12]}.dylib");
    /// <summary>A Windows program lives in its own folder, so the file keeps the exact name a recipe asks for (steam.exe).</summary>
    public string PathFor(string name, string sha256, string exeFile) => Path.Combine(Dir, $"{name}-{sha256[..12]}", exeFile);
    public string PathFor(NativeRef n) => n.Output == "exe" ? PathFor(n.Name, n.Sha256, n.File) : PathFor(n.Name, n.Sha256);

    /// <summary>The Windows path (Z: is the Mac's file system) of a built Windows program, for settings Wine reads.</summary>
    public string WindowsPathFor(NativeRef n) => "Z:" + PathFor(n).Replace('/', '\\');

    public async Task<string> EnsureAsync(NativeLibrary lib, CancellationToken ct = default)
    {
        if (lib.Output == "exe") return await EnsureExeAsync(lib, ct).ConfigureAwait(false);
        var output = PathFor(lib.Name, lib.Sha256);
        if (File.Exists(output)) return output;
        Directory.CreateDirectory(Dir);
        var src = Path.ChangeExtension(output, ".c");
        await File.WriteAllTextAsync(src, lib.Source, ct).ConfigureAwait(false);
        var tmp = output + ".tmp";
        var r = await Proc.RunAsync("/usr/bin/xcrun", ["clang", "-arch", lib.Arch, "-dynamiclib", "-O2", "-Wall", "-o", tmp, src], ct: ct).ConfigureAwait(false);
        if (r.ExitCode != 0 || !File.Exists(tmp))
        {
            File.Delete(tmp);
            throw new BottleException($"Could not build the native library '{lib.Name}' of feature '{lib.Feature}' (needs Xcode's command line tools):\n{r.Stderr}{r.Stdout}");
        }
        File.Move(tmp, output, overwrite: true);   // appears all at once: a half-written library is never used
        return output;
    }

    /// <summary>A Windows program (<c>output: exe</c>), built with the same llvm-mingw the engine build uses.</summary>
    private async Task<string> EnsureExeAsync(NativeLibrary lib, CancellationToken ct)
    {
        var output = PathFor(lib.Name, lib.Sha256, lib.File);
        if (File.Exists(output)) return output;
        var cc = new Testing.ProbeTools(home).FindMingw()
                 ?? throw new BottleException($"The Windows program '{lib.Name}' of feature '{lib.Feature}' needs the mingw compiler. Run:  gamey engine prepare cx-wine-26.3");
        var dir = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, lib.Name + ".c");
        await File.WriteAllTextAsync(src, lib.Source, ct).ConfigureAwait(false);
        var tmp = output + ".tmp";
        var r = await Proc.RunAsync(cc, ["-O2", "-Wall", "-o", tmp, src, "-ladvapi32", "-luser32", "-lshell32"], ct: ct).ConfigureAwait(false);
        if (r.ExitCode != 0 || !File.Exists(tmp))
        {
            File.Delete(tmp);
            throw new BottleException($"Could not build the Windows program '{lib.Name}' of feature '{lib.Feature}':\n{r.Stderr}{r.Stdout}");
        }
        File.Move(tmp, output, overwrite: true);
        return output;
    }

    /// <summary>The libraries of a bottle that are not built (yet), e.g. after the tools folder was cleaned.</summary>
    public IReadOnlyList<NativeRef> Missing(IEnumerable<NativeRef> natives) => natives.Where(n => !File.Exists(PathFor(n))).ToList();
}

using System.Security.Cryptography;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Warmup;

/// <summary>
/// Runs the bundled shader extractor (a self-contained build of AnimeStudio's command line tool) on one block of a game's
/// data. It only reads the game's files; its output goes to a scratch folder that is deleted once the block is stored.
/// </summary>
public sealed class ShaderExtractor
{
    public const string FolderEnv = "GAMEY_SHADER_EXTRACT";

    private readonly string _folder;
    private ShaderExtractor(string folder) => _folder = folder;

    public static ShaderExtractor? Locate(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var candidates = new List<string>();
        if (env(FolderEnv) is { Length: > 0 } custom) candidates.Add(custom);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "shader-extract"));
        candidates.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "tools", "shader-extract")));   // inside Gamey.app
        foreach (var c in candidates)
            if (Directory.Exists(c) && (File.Exists(Path.Combine(c, "AnimeStudio.CLI")) || File.Exists(Path.Combine(c, "AnimeStudio.CLI.dll")))) return new ShaderExtractor(c);
        return null;
    }

    /// <summary>Changes when the extractor build changes: part of every stored block's stamp.</summary>
    public string Version
    {
        get
        {
            var dll = Path.Combine(_folder, "AnimeStudio.CLI.dll");
            var f = File.Exists(dll) ? dll : Path.Combine(_folder, "AnimeStudio.CLI");
            using var s = File.OpenRead(f);
            return Convert.ToHexString(SHA256.HashData(s))[..12].ToLowerInvariant();
        }
    }

    /// <summary>A self-contained build carries its own runtime and starts directly; otherwise it is run with the dotnet on the PATH.</summary>
    private (string File, List<string> Args) Command()
    {
        var exe = Path.Combine(_folder, "AnimeStudio.CLI");
        if (File.Exists(exe) && File.Exists(Path.Combine(_folder, "libhostfxr.dylib"))) return (exe, []);
        return ("dotnet", [Path.Combine(_folder, "AnimeStudio.CLI.dll")]);
    }

    /// <summary>Extracts the shaders (with their DirectX bytecode and a metadata file each) of one block into <paramref name="outDir"/>. Returns how many shader assets were written.</summary>
    public async Task<int> ExtractBlockAsync(string blockDir, string outDir, string game, CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        var (file, args) = Command();
        args.AddRange([blockDir, outDir, "--game", game, "--types", "Shader", "--export_type", "Convert", "--group_assets", "None", "--map_op", "None"]);
        var env = new Dictionary<string, string> { ["ANIMESTUDIO_EXPORT_SHADER_BYTECODE_SIDECARS"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" };
        var r = await Proc.RunAsync(file, args, env: env, ct: ct).ConfigureAwait(false);
        if (r.ExitCode != 0) throw new BottleException($"The shader extractor failed on {Path.GetFileName(blockDir)} (exit code {r.ExitCode}):\n{Tail(r.Stderr + r.Stdout)}");
        return Directory.EnumerateFiles(outDir, "*.shader", SearchOption.TopDirectoryOnly).Count();
    }

    private static string Tail(string s) => string.Join('\n', s.Split('\n').TakeLast(8));
}

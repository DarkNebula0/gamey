using System.Security.Cryptography;
using System.Text;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>
/// The app bundle macOS needs to turn Game Mode on for a game. macOS switches Game Mode on only for a process whose
/// executable is the main executable of a bundle that declares itself a game, and every Wine process runs Wine's bare
/// loader. The patch wine-ntdll-syscall-log (Recall) has ntdll start the programs named in WINE_GAME_MODE from
/// <c>lib/wine/game-mode/&lt;Program&gt;.app/Contents/MacOS/wine</c> instead, but only if that bundle is there:
/// without it the game silently runs without Game Mode. This makes it: a copy of the engine's loader with its own
/// LC_UUID (macOS keys local-network permission by it), the loader's embedded Info.plist plus the game keys, signed
/// ad hoc. No hardened runtime: the loader is unsigned, and the hardened runtime would drop DYLD_* variables that
/// D3DMetal and Gamey's shims rely on.
/// </summary>
public static class GameModeApp
{
    public const string Loader = "lib/wine/x86_64-unix/wine";
    public const string Folder = "lib/wine/game-mode";

    /// <summary>The bundle a program starts from, e.g. Overwatch.exe → lib/wine/game-mode/Overwatch.app.</summary>
    public static string BundleFor(string engineDir, string program)
    {
        var name = Path.GetFileName(program.Replace('\\', '/'));
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return Path.Combine(engineDir, Folder, name + ".app");
    }

    /// <summary>The programs of a WINE_GAME_MODE value (comma-separated file names); empty means Game Mode off.</summary>
    public static IReadOnlyList<string> Programs(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool Exists(string engineDir, string program)
    {
        var b = BundleFor(engineDir, program);
        return File.Exists(Path.Combine(b, "Contents", "Info.plist")) && File.Exists(Path.Combine(b, "Contents", "MacOS", "wine"));
    }

    /// <summary>Makes the bundles that are missing for these programs. Returns the bundles it made.</summary>
    public static async Task<IReadOnlyList<string>> EnsureAsync(string engineDir, IEnumerable<string> programs, CancellationToken ct = default)
    {
        var made = new List<string>();
        foreach (var program in programs)
        {
            if (Exists(engineDir, program)) continue;
            made.Add(await MakeAsync(engineDir, program, ct).ConfigureAwait(false));
        }
        return made;
    }

    public static async Task<string> MakeAsync(string engineDir, string program, CancellationToken ct = default)
    {
        var loader = Path.Combine(engineDir, Loader);
        if (!File.Exists(loader)) throw new EngineBuildException($"Can't make the Game Mode app: {loader} doesn't exist.");
        var bundle = BundleFor(engineDir, program);
        var name = Path.GetFileNameWithoutExtension(bundle);
        var identifier = "dev.gamey.game." + new string(name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

        var data = await File.ReadAllBytesAsync(loader, ct).ConfigureAwait(false);
        var plist = EmbeddedInfoPlist(data) ?? throw new EngineBuildException($"{loader} has no embedded Info.plist.");
        var copy = WithUuid(data, NewUuid(Uuid(data), identifier));

        var staging = bundle + ".making";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        var contents = Path.Combine(staging, "Contents");
        Directory.CreateDirectory(Path.Combine(contents, "MacOS"));
        var exe = Path.Combine(contents, "MacOS", "wine");
        await File.WriteAllBytesAsync(exe, copy, ct).ConfigureAwait(false);
        File.SetUnixFileMode(exe, File.GetUnixFileMode(loader));
        var info = Path.Combine(contents, "Info.plist");
        await File.WriteAllBytesAsync(info, plist, ct).ConfigureAwait(false);

        try
        {
            await Plist(ct, "-convert", "xml1", info);
            foreach (var (key, value) in GameKeys(name, identifier))
                await Plist(ct, value is bool b ? ["-replace", key, "-bool", b ? "YES" : "NO", info] : ["-replace", key, "-string", (string)value, info]);
            await Run(ct, "/usr/bin/codesign", "--force", "--sign", "-", staging);
            await Run(ct, "/usr/bin/codesign", "--verify", "--strict", "--deep", staging);
        }
        catch
        {
            Directory.Delete(staging, true);
            throw;
        }
        if (Directory.Exists(bundle)) Directory.Delete(bundle, true);
        Directory.Move(staging, bundle);
        return bundle;
    }

    public static IEnumerable<(string Key, object Value)> GameKeys(string name, string identifier) =>
    [
        ("CFBundleIdentifier", identifier),
        ("CFBundleName", name),
        ("CFBundleExecutable", "wine"),
        ("LSApplicationCategoryType", "public.app-category.action-games"),
        ("LSSupportsGameMode", true),
        ("GCSupportsGameMode", true),   // the key's name on macOS 14 and 15
        ("NSLocalNetworkUsageDescription", $"{name} looks up your Mac's address on your local network when it starts."),
        ("NSMicrophoneUsageDescription", $"{name} uses the microphone for voice chat."),
    ];

    // ---------------------------------------------------------------- Mach-O (64-bit little-endian, thin)

    private const uint LcSegment64 = 0x19, LcUuid = 0x1b;

    private static IEnumerable<(uint Cmd, int Offset)> LoadCommands(byte[] d)
    {
        if (d.Length < 32 || BitConverter.ToUInt32(d, 0) != 0xfeedfacf)
            throw new EngineBuildException("The Wine loader isn't a 64-bit Mach-O file.");
        var offset = 32;
        var count = BitConverter.ToUInt32(d, 16);
        for (var i = 0; i < count; i++)
        {
            yield return (BitConverter.ToUInt32(d, offset), offset);
            offset += (int)BitConverter.ToUInt32(d, offset + 4);
        }
    }

    private static string Name16(byte[] d, int at) => Encoding.ASCII.GetString(d, at, 16).TrimEnd('\0');

    /// <summary>The bytes of the __TEXT,__info_plist section, without trailing NULs.</summary>
    public static byte[]? EmbeddedInfoPlist(byte[] d)
    {
        foreach (var (cmd, off) in LoadCommands(d))
        {
            if (cmd != LcSegment64 || Name16(d, off + 8) != "__TEXT") continue;
            var sections = BitConverter.ToUInt32(d, off + 64);
            for (var i = 0; i < sections; i++)
            {
                var s = off + 72 + 80 * i;
                if (Name16(d, s) != "__info_plist") continue;
                var size = (int)BitConverter.ToUInt64(d, s + 40);
                var start = (int)BitConverter.ToUInt32(d, s + 48);
                var end = start + size;
                while (end > start && d[end - 1] == 0) end--;
                return d[start..end];
            }
        }
        return null;
    }

    public static byte[] Uuid(byte[] d)
    {
        foreach (var (cmd, off) in LoadCommands(d))
            if (cmd == LcUuid) return d[(off + 8)..(off + 24)];
        throw new EngineBuildException("The Wine loader has no LC_UUID.");
    }

    public static byte[] WithUuid(byte[] d, byte[] uuid)
    {
        var copy = (byte[])d.Clone();
        foreach (var (cmd, off) in LoadCommands(d))
            if (cmd == LcUuid) { uuid.CopyTo(copy, off + 8); return copy; }
        throw new EngineBuildException("The Wine loader has no LC_UUID.");
    }

    /// <summary>A name-based UUID (version 5) from the loader's UUID and the bundle identifier: stable per engine.</summary>
    public static byte[] NewUuid(byte[] old, string identifier)
    {
        var hash = SHA1.HashData([.. old, .. Encoding.UTF8.GetBytes(identifier)]);
        var u = hash[..16];
        u[6] = (byte)((u[6] & 0x0f) | 0x50);
        u[8] = (byte)((u[8] & 0x3f) | 0x80);
        return u;
    }

    private static Task Plist(CancellationToken ct, params string[] args) => Run(ct, "/usr/bin/plutil", args);

    private static async Task Run(CancellationToken ct, string file, params string[] args)
    {
        var r = await Proc.RunAsync(file, args, ct: ct).ConfigureAwait(false);
        if (!r.Ok) throw new EngineBuildException($"Making the Game Mode app failed ({Path.GetFileName(file)} {string.Join(' ', args.Take(2))}): {r.Tail(3)}");
    }
}

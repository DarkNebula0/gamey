using Gamey.Core.Bottles;

namespace Gamey.Core.Engines;

/// <summary>
/// Wine 12.0-rc1 on ARM64 macOS leaves a new prefix's syswow64 empty: wineboot starts the 32-bit setup through
/// syswow64\rundll32.exe, and that file only comes from the setup itself, so the setup never starts
/// (NtCreateUserProcess fails with "file not found" and wineboot moves on without a message). Intel engines
/// fill syswow64 some other way. For an engine that has both aarch64-windows and i386-windows DLLs this copies
/// the 32-bit ones in, so the 32-bit setup can run (BottleService then runs one forced wineboot update).
/// </summary>
public static class Wow64Seed
{
    /// <summary>A prefix with fewer files than this in syswow64 hasn't had its 32-bit DLLs installed.</summary>
    public const int InstalledAtLeast = 100;

    /// <summary>The engine's own folder, from its wine program (…/engine/bin/wine).</summary>
    public static string EngineDir(string wineProgram) => Path.GetDirectoryName(Path.GetDirectoryName(wineProgram))!;

    public static string I386Dir(string wineProgram) => Path.Combine(EngineDir(wineProgram), "lib", "wine", "i386-windows");

    public static bool Needed(BottleLayout layout, string wineProgram)
    {
        var wineDir = Path.Combine(EngineDir(wineProgram), "lib", "wine");
        var sysWow = Path.Combine(layout.DriveC, "windows", "syswow64");
        return Directory.Exists(Path.Combine(wineDir, "aarch64-windows")) && Directory.Exists(Path.Combine(wineDir, "i386-windows"))
            && Directory.Exists(sysWow) && Directory.EnumerateFiles(sysWow).Take(InstalledAtLeast).Count() < InstalledAtLeast;
    }

    /// <summary>Copies the engine's 32-bit DLLs into syswow64 (never over a file that is already there).</summary>
    public static Task ApplyAsync(BottleLayout layout, string wineProgram, CancellationToken ct = default)
    {
        var from = I386Dir(wineProgram);
        var to = Path.Combine(layout.DriveC, "windows", "syswow64");
        try
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
        catch (IOException ex) { throw new BottleException($"Couldn't put the 32-bit DLLs into the bottle: {ex.Message}"); }
        return Task.CompletedTask;
    }
}

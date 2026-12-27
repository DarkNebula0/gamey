using System.Diagnostics;
using System.Text;

namespace Gamey.Core.Bottles;

/// <param name="DetachLog">When set, the program is started in the background (it keeps running after Gamey exits) with its output appended to this file; the result says the process id.</param>
public sealed record WineCommand(string Program, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env, string WorkDir, string? DetachLog = null)
{
    public override string ToString() => $"{Program} {string.Join(' ', Args)}";
}

public sealed record WineResult(int ExitCode, string Output);

/// <summary>Runs Wine. A seam so tests don't need Wine installed.</summary>
public interface IWineRunner
{
    Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default);
}

public sealed class ProcessWineRunner : IWineRunner
{
    private readonly TimeSpan _timeout;
    public ProcessWineRunner(TimeSpan? timeout = null) => _timeout = timeout ?? TimeSpan.FromMinutes(10);

    /// <summary>
    /// The shell command that starts the program in the background. macOS removes every DYLD_* variable when a system
    /// binary such as /bin/sh starts (System Integrity Protection), and Wine needs DYLD_FALLBACK_LIBRARY_PATH to find its
    /// libraries (FreeType, GnuTLS…) – without it fonts break. So the script puts those variables back itself.
    /// </summary>
    public static string DetachScript(IReadOnlyDictionary<string, string> env)
    {
        var dyld = env.Where(kv => kv.Key.StartsWith("DYLD_", StringComparison.Ordinal)).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        string Quote(string v) => "'" + v.Replace("'", "'\\''") + "'";
        var restore = string.Concat(dyld.Select(kv => $"export {kv.Key}={Quote(kv.Value)}; "));
        // perl is a system program, and macOS strips DYLD_* when one starts (as with /bin/sh), so the values also travel under
        // another name and perl puts them back right before it starts the program. Without that Wine finds no FreeType and
        // every window draws without text.
        var keep = string.Concat(dyld.Select(kv => $"export GAMEY_KEEP_{kv.Key}={Quote(kv.Value)}; "));
        // perl starts the program in a session of its own (macOS has no setsid command). Without it the program stays in the
        // starter's process group and dies with it: VS Code ends a task's terminal with the group (Open Steam from the
        // extension showed no window), and a closed terminal sends SIGHUP to its jobs.
        const string perl = "for (keys %ENV) { $ENV{$1} = delete $ENV{$_} if /^GAMEY_KEEP_(DYLD_.+)$/ } POSIX::setsid(); $SIG{HUP} = 'DEFAULT'; exec @ARGV";
        // The terminal sends SIGHUP when its first process ends, and perl needs a moment to start and leave the group: ignore it
        // until the new session exists (perl turns it back on right after setsid).
        return "trap '' HUP; " + restore + keep + $"log=$1; shift; /usr/bin/perl -MPOSIX -e '{perl}' \"$@\" >>\"$log\" 2>&1 </dev/null & echo $!";
    }

    /// <summary>
    /// Variables of the Mac's environment that Wine would hand to Windows programs as Windows settings, with a meaning
    /// there. NoDefaultCurrentDirectoryInExePath (set by some Mac tools, e.g. Claude Code's shell) stops CreateProcess
    /// from looking in the current directory: the Petit Planet installer then can't find the 7z.exe it unpacked
    /// ("zip file size is 0").
    /// </summary>
    public static readonly string[] HostOnlyVariables = ["NoDefaultCurrentDirectoryInExePath"];

    /// <summary>The Mac's environment without <see cref="HostOnlyVariables"/>, then the bottle's own settings.</summary>
    public static void ApplyEnvironment(ProcessStartInfo psi, IReadOnlyDictionary<string, string> env)
    {
        foreach (var name in HostOnlyVariables)
            if (!env.ContainsKey(name)) psi.Environment.Remove(name);
        foreach (var (k, v) in env) psi.Environment[k] = v;
    }

    /// <summary>Starts the program in the background through the shell, so it outlives Gamey; output goes to the log. Returns "pid N".</summary>
    private static async Task<WineResult> StartDetachedAsync(WineCommand command, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = command.WorkDir, RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(DetachScript(command.Env));
        psi.ArgumentList.Add("sh");
        psi.ArgumentList.Add(command.DetachLog!);
        psi.ArgumentList.Add(command.Program);
        foreach (var a in command.Args) psi.ArgumentList.Add(a);
        ApplyEnvironment(psi, command.Env);
        try
        {
            using var p = Process.Start(psi)!;
            var pid = (await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false)).Trim();
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return new WineResult(p.ExitCode, $"pid {pid}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new WineResult(-1, $"Could not start {command.Program}: {ex.Message}"); }
    }

    public async Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default)
    {
        if (command.DetachLog is not null) return await StartDetachedAsync(command, ct).ConfigureAwait(false);
        var psi = new ProcessStartInfo(command.Program)
        {
            WorkingDirectory = command.WorkDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in command.Args) psi.ArgumentList.Add(a);
        ApplyEnvironment(psi, command.Env);

        using var p = new Process { StartInfo = psi };
        var output = new StringBuilder();
        void Add(string? line) { if (line is not null) lock (output) output.AppendLine(line); }
        p.OutputDataReceived += (_, e) => Add(e.Data);
        p.ErrorDataReceived += (_, e) => Add(e.Data);

        try { p.Start(); }
        catch (Exception ex) { return new WineResult(-1, $"Could not start {command.Program}: {ex.Message}"); }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            Add(ct.IsCancellationRequested ? "Cancelled." : $"Timed out after {_timeout.TotalMinutes:0} minutes.");
            return new WineResult(-1, output.ToString());
        }
        p.WaitForExit(); // flush async output
        return new WineResult(p.ExitCode, output.ToString());
    }
}

/// <summary>Finds a Wine program. Order: recipe setting, GAMEY_WINE, Gamey's runtime store, PATH.</summary>
public sealed class WineLocator
{
    private readonly string _home;
    private readonly Func<string, string?> _env;

    public WineLocator(string home, Func<string, string?>? env = null)
    {
        _home = home;
        _env = env ?? Environment.GetEnvironmentVariable;
    }

    public string? Locate(string? recipeProgram, string? version) => Locate(recipeProgram, version, null, requireEngine: false);

    /// <summary>
    /// With <paramref name="requireEngine"/> (the recipe names an engine) only an explicit choice or the built engine
    /// counts: a Wine that merely happens to be installed lacks the patches the recipe asked for.
    /// </summary>
    public string? Locate(string? recipeProgram, string? version, string? builtEngineWine, bool requireEngine)
    {
        if (!string.IsNullOrWhiteSpace(recipeProgram) && File.Exists(recipeProgram)) return recipeProgram;

        var fromEnv = _env("GAMEY_WINE");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv)) return fromEnv;

        if (builtEngineWine is not null && File.Exists(builtEngineWine)) return builtEngineWine;
        if (requireEngine) return null;

        if (!string.IsNullOrWhiteSpace(version))
        {
            var stored = Path.Combine(_home, "runtimes", "wine", version, "bin", "wine");
            if (File.Exists(stored)) return stored;
        }

        foreach (var dir in (_env("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in new[] { "wine64", "wine" })
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }
}

/// <summary>Builds the Wine commands that initialize a bottle – entirely from the bottle's settings.</summary>
public static class WineInitializer
{
    /// <summary>
    /// The environment Wine runs with in this bottle. Later wins: engine, then recipe, then what Gamey computes.
    /// <paramref name="forInit"/> adds the init-only Mono/Gecko override, so setup never stops to offer downloads.
    /// </summary>
    public static Dictionary<string, string> Environment(BottleLayout layout, BottleSettings settings, string wineProgram, bool forInit, string? home = null)
    {
        var w = settings.Wine;
        var env = new Dictionary<string, string> { ["WINEDEBUG"] = "-all" };

        foreach (var (k, v) in settings.EngineEnvironment) env[k] = Placeholders.Expand(v, layout, wineProgram, home, settings.Runtimes, settings.Native);   // what the engine needs
        foreach (var (k, v) in settings.Environment) env[k] = Placeholders.Expand(v, layout, wineProgram, home, settings.Runtimes, settings.Native);        // the recipe's own settings win

        var overrides = forInit ? "mscoree,mshtml=" : "";
        if (settings.DllOverrides.Count > 0) overrides += (overrides.Length > 0 ? ";" : "") + DllOverrides.ToWineString(settings.DllOverrides);
        // A WINEDLLOVERRIDES set under 'environment' (a debug tag such as wined3d-instead) is added after the computed ones, so it wins.
        if (env.TryGetValue("WINEDLLOVERRIDES", out var explicitOverrides) && explicitOverrides.Length > 0)
            overrides += (overrides.Length > 0 ? ";" : "") + explicitOverrides;
        if (overrides.Length > 0) env["WINEDLLOVERRIDES"] = overrides;
        switch (w.Sync)
        {
            case "msync": env["WINEMSYNC"] = "1"; break;
            case "esync": env["WINEESYNC"] = "1"; break;
        }
        env["WINEARCH"] = w.Architecture switch
        {
            "64-bit" => "win64",
            "32-bit" => "win32",
            var other => throw new ArgumentException($"Unknown architecture '{other}'. Use 64-bit or 32-bit."),
        };
        env["WINEPREFIX"] = layout.Prefix;                                  // always the bottle's own prefix
        return env;
    }

    public static IReadOnlyList<WineCommand> Build(BottleLayout layout, BottleSettings settings, string wineProgram, string? home = null)
    {
        var w = settings.Wine;
        var env = Environment(layout, settings, wineProgram, forInit: true, home);

        var commands = new List<WineCommand> { new(wineProgram, ["wineboot", "--init"], env, layout.Root) };

        if (!string.IsNullOrWhiteSpace(w.WindowsVersion))
        {
            if (!Recipes.KeyHints.WindowsVersions.TryGetValue(w.WindowsVersion, out var code))
                throw new ArgumentException($"Unknown Windows version '{w.WindowsVersion}'. Use one of: {string.Join(", ", Recipes.KeyHints.WindowsVersions.Keys)}.");
            commands.Add(new WineCommand(wineProgram, ["winecfg", "-v", code], env, layout.Root));
        }

        foreach (var (key, values) in settings.Registry.OrderBy(k => k.Key, StringComparer.Ordinal))
            foreach (var (name, value) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
                commands.Add(new WineCommand(wineProgram,
                    [.. (Recipes.KeyHints.IsDefaultRegistryValue(name) ? new[] { "reg", "add", key, "/ve" } : ["reg", "add", key, "/v", name]),
                     "/t", value.WineType, "/d", Placeholders.Expand(value.Data, layout, wineProgram, home, settings.Runtimes, settings.Native), "/f"], env, layout.Root));
        if (home is not null && SharedSteam.Uses(settings))
            commands.Add(new WineCommand(wineProgram, SharedSteam.MachineGuidArguments(home), env, layout.Root));   // so Steam's saved login opens in every Steam bottle
        if (home is not null && SharedSteam.Uses(settings) && SharedSteam.RestoreLoginArguments(home) is { } restore)
            commands.Add(new WineCommand(wineProgram, restore, env, layout.Root));   // Steam's saved login, so a new or recreated prefix doesn't ask for it again
        return commands;
    }
}


/// <summary>
/// Words in braces that recipes can use in settings: {engine} (the folder of the Wine being used, when it lives in
/// a bin folder), {bottle}, {prefix}, {mods}, {runtime:name}, {native:name} and {native-win:name} (the Windows path of a Windows program a feature built). Anything else is left as written.
/// </summary>
public static class Placeholders
{
    private static readonly System.Text.RegularExpressions.Regex RuntimeWord = new(@"\{runtime:(?<name>[A-Za-z0-9_.-]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex NativeWord = new(@"\{native:(?<name>[a-z0-9-]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex NativeWinWord = new(@"\{native-win:(?<name>[a-z0-9-]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <param name="home">Gamey's storage folder; with <paramref name="runtimes"/> it makes {runtime:name} (the imported files of a runtime this bottle uses) work.</param>
    /// <param name="natives">With <paramref name="home"/> it makes {native:name} (a library a feature of this bottle built from source) work.</param>
    public static string Expand(string value, BottleLayout layout, string wineProgram, string? home = null, IReadOnlyList<Recipes.RuntimeUse>? runtimes = null,
        IReadOnlyList<NativeRef>? natives = null)
    {
        if (!value.Contains('{')) return value;
        var bin = Path.GetDirectoryName(wineProgram);
        var engine = bin is not null && Path.GetFileName(bin) == "bin" ? Path.GetDirectoryName(bin) : null;
        var result = value.Replace("{bottle}", layout.Root).Replace("{prefix}", layout.Prefix).Replace("{mods}", layout.Mods);
        if (home is not null && runtimes is not null)
            result = RuntimeWord.Replace(result, m =>
                runtimes.FirstOrDefault(r => r.Name == m.Groups["name"].Value) is { } r
                    ? new Engines.RuntimeStore(home).DirFor(r.Name, r.Version)
                    : m.Value);
        if (home is not null && natives is not null)
            result = NativeWord.Replace(result, m =>
                natives.FirstOrDefault(n => n.Name == m.Groups["name"].Value) is { } n ? new NativeBuilder(home).PathFor(n) : m.Value);
        if (home is not null && natives is not null)
            result = NativeWinWord.Replace(result, m =>
                natives.FirstOrDefault(n => n.Name == m.Groups["name"].Value && n.Output == "exe") is { } n ? new NativeBuilder(home).WindowsPathFor(n) : m.Value);
        return engine is null ? result : result.Replace("{engine}", engine);
    }
}

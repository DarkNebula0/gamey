using System.Text.RegularExpressions;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

public sealed record ToolCheck(string Need, bool Ok, string Detail, string? Hint);

public interface IToolProbe
{
    /// <summary>Full path of a program, or null.</summary>
    string? Find(string tool);
    /// <summary>First line of the program's --version output.</summary>
    string? VersionOutput(string path);
    bool RosettaWorks();
    bool Exists(string path);
}

public sealed class SystemToolProbe : IToolProbe
{
    private readonly string[] _extra;
    public SystemToolProbe(string home) => _extra =
    [
        "/opt/homebrew/bin", "/opt/homebrew/opt/bison/bin", "/opt/homebrew/opt/flex/bin",
        "/usr/local/bin", "/usr/local/opt/bison/bin", "/usr/local/opt/flex/bin",
        .. Directory.Exists(Path.Combine(BuildFolder.For(home), "toolchains")) ? Directory.GetDirectories(Path.Combine(BuildFolder.For(home), "toolchains")).Select(d => Path.Combine(d, "bin")) : [],
    ];

    public string? Find(string tool)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        // Prefer newer copies installed by Homebrew over the system's old ones (macOS ships bison 2.3).
        foreach (var dir in _extra.Concat(path.Split(':', StringSplitOptions.RemoveEmptyEntries)))
        {
            var c = Path.Combine(dir, tool);
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public string? VersionOutput(string path)
    {
        var r = Proc.Run(path, ["--version"]);
        var text = (r.Stdout + r.Stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return text?.Trim();
    }

    public bool RosettaWorks() => Proc.Run("/usr/bin/arch", ["-x86_64", "/usr/bin/true"]).Ok;
    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}

/// <summary>Checks the tools an engine says it needs to be built. Looks, never installs.</summary>
public sealed class EngineDoctor
{
    private readonly IToolProbe _probe;
    private readonly string _home;

    private readonly Func<CodeSigning> _signing;

    public EngineDoctor(string home, IToolProbe? probe = null, Func<CodeSigning>? signing = null)
    {
        _home = home; _probe = probe ?? new SystemToolProbe(home); _signing = signing ?? (() => CodeSigning.Current());
    }

    public static Version? ParseVersion(string? text)
    {
        var m = text is null ? null : Regex.Match(text, @"\d+(\.\d+){1,3}");
        return m is { Success: true } && Version.TryParse(m.Value, out var v) ? v : null;
    }

    public IReadOnlyList<ToolCheck> Check(EngineDefinition engine) => engine.Needs.Select(n => CheckOne(n, engine)).ToList();

    private ToolCheck CheckOne(string need, EngineDefinition engine)
    {
        var parts = need.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = parts[0];
        var min = parts.Length > 1 ? ParseVersion(parts[1]) : null;

        switch (name)
        {
            case "rosetta":
                return _probe.RosettaWorks()
                    ? new(need, true, "Rosetta is installed.", null)
                    : new(need, false, "Rosetta isn't installed. Intel programs can't run without it.", "softwareupdate --install-rosetta --agree-to-license");
            case "x86_64-homebrew":
                return _probe.Exists("/usr/local/bin/brew")
                    ? new(need, true, "Homebrew for Intel is installed in /usr/local.", null)
                    : new(need, false, "Homebrew for Intel isn't installed. Wine is built as an Intel program, so its libraries must be Intel too.",
                        "arch -x86_64 /bin/bash -c \"$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)\"");
            case "mingw":
            {
                // Wine builds its Windows-side parts with a cross compiler, for the engine's own Windows (x86_64 or ARM64)
                // and for 32-bit Windows.
                string? Compiler(string triple) => _probe.Find($"{triple}-w64-mingw32-clang") ?? _probe.Find($"{triple}-w64-mingw32-gcc");
                var (mainTriple, mainLabel) = engine.Architecture == "arm64" ? ("aarch64", "ARM64") : ("x86_64", "64-bit");
                var main = Compiler(mainTriple); var x32 = Compiler("i686");
                return main is not null && x32 is not null
                    ? new(need, true, $"Found {main} and {x32}.", null)
                    : new(need, false, $"No Windows cross-compiler for {(main is null ? mainLabel : "")}{(main is null && x32 is null ? " and " : "")}{(x32 is null ? "32-bit" : "")} Windows was found.",
                        "gamey engine prepare <engine>   (installs llvm-mingw into Gamey's own toolchains folder), or:  brew install mingw-w64");
            }
            case "cross-arch-signing":
            {
                // ARM64 Wine runs x86 code only with Apple's cross-architecture entitlement: the user's own identity and profile.
                var s = _signing();
                return s.Problem() is { } problem
                    ? new(need, false, problem, CodeSigning.Hint)
                    : new(need, true, $"Signing as {s.Identity} with {Path.GetFileName(s.ProvisioningProfile)}.", null);
            }
        }

        var path = _probe.Find(name);
        if (path is null) return new(need, false, $"'{name}' wasn't found.", $"gamey engine prepare <engine>   (builds it into Gamey's toolchains folder), or:  brew install {name}");
        if (min is null) return new(need, true, $"Found {path}.", null);

        var v = ParseVersion(_probe.VersionOutput(path));
        if (v is null) return new(need, false, $"Found {path}, but couldn't tell its version (need {min} or newer).", $"brew install {name}");
        return v >= min
            ? new(need, true, $"Found {path} (version {v}).", null)
            : new(need, false, $"Found {path}, but it is version {v} and {min} or newer is needed.", $"gamey engine prepare <engine>   (builds a current one into Gamey's toolchains folder), or:  brew install {name}");
    }
}

namespace Gamey.Core.Testing.Checks;

public static class CheckLevel
{
    /// <summary>A failure here means the thing under test does not work.</summary>
    public const string Required = "required";
    /// <summary>Useful to know (developer tools, extras), but games run without it: a failure is shown as a warning.</summary>
    public const string Advisory = "advisory";
}

public static class CheckStatus
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    /// <summary>An advisory check that didn't pass.</summary>
    public const string Warn = "warn";
    /// <summary>Not measured (and therefore not proven), with the reason in the summary.</summary>
    public const string Skipped = "skipped";
}

/// <summary>What a check says in the test file.</summary>
public sealed class CheckSpec
{
    public string? Id { get; set; }
    public string? Level { get; set; } = CheckLevel.Required;
}

/// <summary>The outcome of one check, with the evidence it is based on.</summary>
public sealed class CheckResult
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Level { get; set; } = CheckLevel.Required;
    public string Status { get; set; } = CheckStatus.Skipped;
    public string Summary { get; set; } = "";
    public List<string> Evidence { get; set; } = new();
    /// <summary>What to do about it (shown when the check didn't pass).</summary>
    public string? Fix { get; set; }

    public static CheckResult Pass(string summary, params string[] evidence) => new() { Status = CheckStatus.Pass, Summary = summary, Evidence = evidence.ToList() };
    public static CheckResult Fail(string summary, string? fix = null, params string[] evidence) => new() { Status = CheckStatus.Fail, Summary = summary, Fix = fix, Evidence = evidence.ToList() };
    public static CheckResult Skip(string reason) => new() { Status = CheckStatus.Skipped, Summary = reason };
}

/// <summary>The result of running a tool on the Mac.</summary>
public sealed record ToolRun(bool Found, int ExitCode, string Output, bool ProducedOutput = true)
{
    public bool Ok => Found && ExitCode == 0 && ProducedOutput;
    public static ToolRun Missing(string why = "") => new(false, -1, why);
}

/// <summary>The Mac itself.</summary>
public sealed class MacFacts
{
    public string Architecture { get; set; } = "";
    public string MacOsVersion { get; set; } = "";
    public string Chip { get; set; } = "";
    public bool HasMetalDevice { get; set; }
    public string GpuName { get; set; } = "";
    public bool UnifiedMemory { get; set; }
    public long MemoryMb { get; set; }
    public bool RosettaInstalled { get; set; }
}

/// <summary>What a program run inside the bottle reported: <c>key=value</c> lines.</summary>
public sealed class ProbeFacts
{
    public bool Ran { get; set; }
    public int ExitCode { get; set; }
    public Dictionary<string, string> Values { get; set; } = new();
    public string Output { get; set; } = "";

    public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    public static ProbeFacts Parse(string text, int exitCode = 0, bool ran = true)
    {
        var f = new ProbeFacts { Ran = ran, ExitCode = exitCode, Output = text };
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith('#') || line.Contains(' ') && line.IndexOf(' ') < eq) continue;
            f.Values[line[..eq]] = line[(eq + 1)..];
        }
        return f;
    }
}

/// <summary>
/// Everything the checks need, collected once up front. The checks themselves only read this, so each can be tested with
/// invented data – including the data that should make it fail.
/// </summary>
public sealed class CheckContext
{
    public MacFacts? Mac { get; set; }

    // the bottle
    public string? WineProgram { get; set; }
    public string? BaseWineProgram { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
    public List<string> RuntimeOptions { get; set; } = new();
    public bool HudRequested { get; set; }
    public Func<string, bool> PathExists { get; set; } = p => File.Exists(p) || Directory.Exists(p);

    // the runtime
    public string RuntimeName { get; set; } = "d3dmetal";
    public string? RuntimeVersion { get; set; }
    public string? RuntimeDir { get; set; }
    public string? FrameworkVersion { get; set; }
    public IReadOnlyDictionary<string, string>? RecordedHashes { get; set; }
    public IReadOnlyDictionary<string, string>? ActualHashes { get; set; }

    // the engine copy that carries the runtime, and the untouched engine it was made from
    public IReadOnlyDictionary<string, string?>? EngineCopyHashes { get; set; }
    public string? BaseEngineD3d11Sha { get; set; }

    // runs inside the bottle
    public ProbeFacts? Probe { get; set; }
    public ProbeFacts? Control { get; set; }

    // looking at the running Wine process from outside
    public IReadOnlyList<string>? MappedImages { get; set; }
    public string? InProcessNote { get; set; }

    // developer tools
    public ToolRun? MetalCompiler { get; set; }
    public ToolRun? ShaderConverter { get; set; }
    public ToolRun? GpuCapture { get; set; }
}

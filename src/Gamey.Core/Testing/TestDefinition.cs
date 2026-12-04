using Gamey.Core.Recipes;
using Gamey.Core.Engines;
using YamlDotNet.Serialization;

namespace Gamey.Core.Testing;

public sealed class TestArm
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
    /// <summary>Needs a real mouse (the patch's raw-hardware path), so the runner asks a person instead of injecting.</summary>
    public bool Hardware { get; set; }
}

public sealed class TestInput
{
    public double RateHz { get; set; } = 1000;
    public double Seconds { get; set; } = 3;
    public long Dx { get; set; } = 3;
    public long Dy { get; set; }
}

public sealed class TestMetric
{
    public string? Name { get; set; }
    public string? Label { get; set; }
    public string? Better { get; set; } = "higher";   // higher | lower | info
    public string? Unit { get; set; }
}

/// <summary>recipes/tests/&lt;name&gt;.yml – a repeatable measurement with two or more ways of running (arms) to compare.</summary>
public sealed class TestDefinition
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    /// <summary>"compare" (default): ways of running measured against each other. "check": a list of yes/no checks with evidence.</summary>
    public string? Type { get; set; }
    public List<Checks.CheckSpec> Checks { get; set; } = new();
    [YamlIgnore] public bool IsCheck => string.Equals(Type, "check", StringComparison.OrdinalIgnoreCase);
    /// <summary>Windows program: the C source text itself (built with the managed mingw) that measures inside the bottle.</summary>
    public string? Program { get; set; }
    public List<string> Libraries { get; set; } = new();
    /// <summary>Mac program: the Swift source text itself that produces the input.</summary>
    public string? Driver { get; set; }
    public TestInput Input { get; set; } = new();
    public int Runs { get; set; } = 3;
    public List<TestArm> Arms { get; set; } = new();
    public List<TestMetric> Metrics { get; set; } = new();

    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string FilePath { get; set; } = "";
    [YamlIgnore] public string Folder => Path.GetDirectoryName(FilePath) ?? "";

    public static readonly string[] KnownMetrics =
        ["delivery_error_pct", "received_ratio", "events_per_s", "interval_p50_ms", "interval_p99_ms", "latency_p50_ms", "latency_p95_ms"];

    public static TestDefinition Parse(string yaml, string filePath)
    {
        var def = DefYaml.De.Deserialize<TestDefinition>(yaml) ?? new TestDefinition();
        def.FilePath = filePath;
        def.Id = Path.GetFileNameWithoutExtension(filePath);
        return def;
    }

    public static TestDefinition Load(string filePath) => Parse(File.ReadAllText(filePath), filePath);

    /// <summary>The source is part of the recipe. A lone file name or path is the old way and is refused with a hint.</summary>
    private static string? CheckSource(string? text, string key, string what, string example)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (RecipeResolver.LooksLikeFilePath(text))
            return $"'{key}' points at the file '{text.Trim()}'. Recipes are self-contained: put the {what} source text right into the recipe, as a block:  {key}: |  {example}";
        return null;
    }

    public IReadOnlyList<DefinitionProblem> Validate() => IsCheck ? ValidateCheck() : ValidateCompare();

    private List<DefinitionProblem> ValidateCheck()
    {
        var p = new List<DefinitionProblem>();
        if (string.IsNullOrWhiteSpace(Name)) p.Add(new(true, "The test has no name.", "Add a line like:  name: Metal is available and usable"));
        if (string.IsNullOrWhiteSpace(Program)) p.Add(new(true, "The test doesn't say which Windows program looks inside the bottle.", "Add:  program: |  followed by the C source"));
        else if (CheckSource(Program, "program", "C", "#include <windows.h> …") is { } pm) p.Add(new(true, pm, ""));
        if (CheckSource(Driver, "driver", "Swift", "import Foundation …") is { } dm) p.Add(new(true, dm, ""));
        if (Checks.Count == 0) p.Add(new(true, "A check test needs a list of 'checks'.", "Known checks: " + string.Join(", ", Testing.Checks.MetalChecks.KnownIds)));
        var seen = new HashSet<string>();
        foreach (var c in Checks)
        {
            if (string.IsNullOrWhiteSpace(c.Id)) { p.Add(new(true, "A check has no 'id'.")); continue; }
            if (!seen.Add(c.Id)) p.Add(new(true, $"The check '{c.Id}' is listed twice."));
            if (!Testing.Checks.MetalChecks.KnownIds.Contains(c.Id))
                p.Add(new(true, $"Unknown check '{c.Id}'.", Recipes.KeyHints.Suggest(c.Id, Testing.Checks.MetalChecks.KnownIds) is { } s ? $"Did you mean '{s}'?" : "Known checks: " + string.Join(", ", Testing.Checks.MetalChecks.KnownIds)));
            if (c.Level is not (Testing.Checks.CheckLevel.Required or Testing.Checks.CheckLevel.Advisory))
                p.Add(new(true, $"Check '{c.Id}': 'level' must be required or advisory."));
        }
        if (Type is not null && !IsCheck && !string.Equals(Type, "compare", StringComparison.OrdinalIgnoreCase))
            p.Add(new(true, $"Unknown test type '{Type}'.", "Use compare or check."));
        return p;
    }

    private List<DefinitionProblem> ValidateCompare()
    {
        var p = new List<DefinitionProblem>();
        if (Type is not null && !string.Equals(Type, "compare", StringComparison.OrdinalIgnoreCase))
            p.Add(new(true, $"Unknown test type '{Type}'.", "Use compare or check."));
        if (string.IsNullOrWhiteSpace(Name)) p.Add(new(true, "The test has no name.", "Add a line like:  name: Mouse input"));
        if (string.IsNullOrWhiteSpace(Program)) p.Add(new(true, "The test doesn't say which Windows program measures.", "Add:  program: |  followed by the C source"));
        else if (CheckSource(Program, "program", "C", "#include <windows.h> …") is { } pm) p.Add(new(true, pm, ""));
        if (string.IsNullOrWhiteSpace(Driver)) p.Add(new(true, "The test doesn't say which Mac program produces the input.", "Add:  driver: |  followed by the Swift source"));
        else if (CheckSource(Driver, "driver", "Swift", "import Foundation …") is { } dm) p.Add(new(true, dm, ""));
        if (Arms.Count < 2) p.Add(new(true, "A test compares ways of running, so it needs at least two 'arms'.", "List them under 'arms:' – for example 'stock' and 'with the feature'."));
        var names = new HashSet<string>();
        foreach (var a in Arms)
        {
            if (string.IsNullOrWhiteSpace(a.Name)) p.Add(new(true, "An arm has no name."));
            else if (!names.Add(a.Name)) p.Add(new(true, $"Two arms are called '{a.Name}'."));
        }
        if (Runs < 1 || Runs > 20) p.Add(new(true, "'runs' must be between 1 and 20.", "Three is a good start."));
        if (Input.RateHz <= 0 || Input.Seconds <= 0 || Input.Dx == 0 && Input.Dy == 0)
            p.Add(new(true, "The input needs a rate, a duration and some movement.", "Under 'input:' set rate_hz, seconds and dx."));
        if (Metrics.Count == 0) p.Add(new(true, "The test lists no metrics.", "Add some under 'metrics:' – known ones: " + string.Join(", ", KnownMetrics)));
        foreach (var m in Metrics)
        {
            if (m.Name is null || !KnownMetrics.Contains(m.Name))
                p.Add(new(true, $"Unknown metric '{m.Name}'.", "Known metrics: " + string.Join(", ", KnownMetrics)));
            if (m.Better is not ("higher" or "lower" or "info"))
                p.Add(new(true, $"Metric '{m.Name}': 'better' must be higher, lower or info."));
        }
        return p;
    }
}

using Gamey.Core.Bottles;

namespace Gamey.Core.Testing.Checks;

/// <summary>What was collected for a run, plus what the report needs to say about where it ran.</summary>
public sealed record CollectedFacts(CheckContext Context, string? Engine, string? EngineFingerprint, string? Runtime, string? RuntimeFiles);

/// <summary>Gathers the facts (runs programs in the bottle, looks at the Mac). A seam so the checklist logic is tested without Wine.</summary>
public interface ICheckHost
{
    Task<CollectedFacts> CollectAsync(TestDefinition test, string bottleSlug, CheckRunOptions options, CancellationToken ct);
}

public sealed record CheckRunOptions
{
    public Action<string>? Progress { get; init; }
    /// <summary>Developer switch: run on the plain built engine, without D3DMetal. A test that still says USABLE then is broken.</summary>
    public bool UseBaseEngine { get; init; }
}

public sealed class CheckRunner(ICheckHost host)
{
    public async Task<CheckReport> RunAsync(TestDefinition test, string bottleSlug, CheckRunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new CheckRunOptions();
        var problems = test.Validate().Where(p => p.IsError).ToList();
        if (problems.Count > 0) throw new BottleException("This test has problems:\n" + string.Join("\n", problems.Select(p => "  • " + p.Message)));
        if (!test.IsCheck) throw new BottleException($"'{test.Id}' is a comparison test, not a check test.");

        var facts = await host.CollectAsync(test, bottleSlug, options, ct).ConfigureAwait(false);
        var results = new List<CheckResult>();
        foreach (var spec in test.Checks)
        {
            ct.ThrowIfCancellationRequested();
            options.Progress?.Invoke($"checking: {MetalChecks.TitleOf(spec.Id!)}…");
            CheckResult r;
            try { r = MetalChecks.Evaluate(spec.Id!, facts.Context); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = CheckResult.Fail($"The check itself crashed: {ex.Message}"); }
            r.Id = spec.Id!;
            r.Title = MetalChecks.TitleOf(spec.Id!);
            r.Level = spec.Level ?? CheckLevel.Required;
            if (r.Level == CheckLevel.Advisory && r.Status == CheckStatus.Fail) r.Status = CheckStatus.Warn;   // extras never decide the verdict
            results.Add(r);
        }

        var c = facts.Context;
        return new CheckReport
        {
            Test = test.Id, TestName = test.Name ?? test.Id, Date = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm"), Bottle = bottleSlug,
            Engine = facts.Engine, EngineFingerprint = facts.EngineFingerprint, WineProgram = c.WineProgram,
            Runtime = facts.Runtime, RuntimeFiles = facts.RuntimeFiles,
            MacOs = c.Mac?.MacOsVersion, Chip = c.Mac?.Chip, GameyVersion = typeof(CheckRunner).Assembly.GetName().Version?.ToString(3),
            Verdict = CheckReport.VerdictFor(results), DeveloperTools = CheckReport.DeveloperToolsLine(results), Results = results,
        };
    }
}

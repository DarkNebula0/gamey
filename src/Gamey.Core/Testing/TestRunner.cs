using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Testing;

/// <summary>The raw files one repetition produced.</summary>
public sealed record RawRun(string ProbeText, string SentCsv, IReadOnlyList<string> PatchStats);

/// <summary>Does one repetition of one arm. A seam so the report logic is tested without Wine.</summary>
public interface IRunExecutor
{
    Task<RawRun> ExecuteAsync(TestDefinition test, TestArm arm, int index, CancellationToken ct);
}

public sealed record TestRunOptions
{
    public int? Runs { get; init; }
    public Action<string>? Progress { get; init; }
}

public sealed class TestRunner(IRunExecutor executor)
{
    public async Task<TestReport> RunAsync(TestDefinition test, string bottle, string? engine, string? fingerprint, double expectedRatio,
        TestRunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new TestRunOptions();
        var problems = test.Validate().Where(p => p.IsError).ToList();
        if (problems.Count > 0) throw new BottleException("This test has problems:\n" + string.Join("\n", problems.Select(p => "  • " + p.Message)));

        var runs = options.Runs ?? test.Runs;
        var report = new TestReport
        {
            Test = test.Id, TestName = test.Name ?? test.Id, Date = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm"),
            Bottle = bottle, Engine = engine, EngineFingerprint = fingerprint, ExpectedRatio = expectedRatio, Runs = runs,
            MacOs = Environment.OSVersion.Version.ToString(),
        };

        foreach (var arm in test.Arms)
        {
            var result = new ArmResult { Name = arm.Name!, Description = arm.Description, Environment = new(arm.Environment) };
            report.Arms.Add(result);
            if (arm.Hardware) { result.Skipped = "it needs a real mouse (synthetic input can't reach the raw-hardware path)."; continue; }
            for (var i = 1; i <= runs; i++)
            {
                ct.ThrowIfCancellationRequested();
                options.Progress?.Invoke($"{arm.Name}: run {i}/{runs}…");
                var raw = await executor.ExecuteAsync(test, arm, i, ct).ConfigureAwait(false);
                var probe = MouseMetrics.ParseProbe(raw.ProbeText);
                var metrics = MouseMetrics.Compute(probe, MouseMetrics.ParseSent(raw.SentCsv), test.Input.Seconds, expectedRatio);
                if (metrics.Count == 0) throw new BottleException($"Arm '{arm.Name}', run {i}: nothing was sent, so there is nothing to measure.");
                result.Runs.Add(new Dictionary<string, double>(metrics));
                result.PatchCounters.Add(new Dictionary<string, double>(MouseMetrics.PatchCounters(raw.PatchStats, "mouse-probe.exe")));
            }
        }
        report.Compare(test.Metrics);
        return report;
    }

    /// <summary>Retina mode makes Wine count mouse movement in pixels, so twice as many counts arrive.</summary>
    public static double ExpectedRatio(BottleSettings settings) =>
        settings.Registry.TryGetValue(@"HKCU\Software\Wine\Mac Driver", out var v) && v.TryGetValue("RetinaMode", out var r) && r.Data == "Y" ? 2 : 1;
}

/// <summary>The real thing: probe inside the bottle, injector on the Mac, side by side.</summary>
public sealed class BottleRunExecutor(BottleService service, string slug, ProbeTools tools) : IRunExecutor
{
    public async Task<RawRun> ExecuteAsync(TestDefinition test, TestArm arm, int index, CancellationToken ct)
    {
        var bottle = service.Get(slug);
        var probeExe = await tools.EnsureProgramAsync(test, ct).ConfigureAwait(false);
        var driver = await tools.EnsureDriverAsync(test, ct).ConfigureAwait(false);

        var dir = Path.Combine(bottle.Layout.Logs, "tests");
        Directory.CreateDirectory(dir);
        var tag = $"{test.Id}-{arm.Name}-{index}-{DateTime.Now:HHmmssfff}";
        var result = Path.Combine(dir, tag + ".txt");
        var sent = Path.Combine(dir, tag + ".send.csv");
        var ready = result + ".ready";
        var statsPrefix = Path.Combine(dir, tag + "-stats");

        var env = new Dictionary<string, string>(arm.Environment) { ["WINEMAC_INPUT_STATS"] = statsPrefix };
        var i = test.Input;
        var probe = service.RunAsync(slug, probeExe, [result, ((int)Math.Ceiling(i.Seconds) + 3).ToString()],
            new RunOptions { ExtraEnvironment = env, LogName = "test-" + tag, Timeout = TimeSpan.FromSeconds(i.Seconds + 60) }, ct);
        var inject = Proc.RunAsync(driver, [ready, sent, F(i.RateHz), F(i.Seconds), i.Dx.ToString(), i.Dy.ToString()], ct: ct);

        var inj = await inject.ConfigureAwait(false);
        var run = await probe.ConfigureAwait(false);
        if (inj.ExitCode == 77) throw new BottleException("macOS has not allowed Gamey's input injector. Open System Settings → Privacy & Security → Accessibility, switch on your terminal (or Gamey), then run the test again.");
        if (inj.ExitCode != 0) throw new BottleException($"The input injector failed (exit {inj.ExitCode}): {inj.Stderr}{inj.Stdout}");
        if (!File.Exists(result)) throw new BottleException($"The test program produced no result. See {run.LogFile}");

        var stats = Directory.GetFiles(dir, Path.GetFileName(statsPrefix) + "-*.jsonl").SelectMany(File.ReadAllLines).ToList();
        return new RawRun(File.ReadAllText(result), File.ReadAllText(sent), stats);
    }

    private static string F(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

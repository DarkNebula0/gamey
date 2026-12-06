using Gamey.Core.Bottles;
using Gamey.Core.Warmup;

namespace Gamey.Core.Tests.Bottles;

/// <summary>Plays the warm-up helper: reads its arguments the way the real one does and writes the result file for its shard.</summary>
internal sealed class FakeHelperRunner(FakeWineRunner inner, string program, bool writeResults = true) : IWineRunner
{
    public List<WineCommand> HelperRuns { get; } = new();
    public Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default)
    {
        if (command.Args.Count == 7 && command.Args[0].EndsWith(program))
        {
            HelperRuns.Add(command);
            if (writeResults)
            {
                int shard = int.Parse(command.Args[3]), shards = int.Parse(command.Args[4]);
                var lines = File.ReadLines(Path.Combine(WarmupHelper.UnixPath(command.Args[1]), WarmupPlanner.PlanFile)).Count();
                var mine = Enumerable.Range(0, lines).Count(i => i % shards == shard);
                File.WriteAllText(WarmupHelper.UnixPath(command.Args[6]), $"ok={mine}\nmissing=0\nrtfail=0\nfailed=0\nrecorded={lines}\nshard={mine}\nseconds=2.5\nslow=0\nmaxms=1\n");
            }
        }
        return inner.RunAsync(command, ct);
    }
}

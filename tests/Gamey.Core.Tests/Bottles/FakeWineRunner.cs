using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

/// <summary>Stands in for Wine: records commands and, like wineboot, creates the prefix files.</summary>
public sealed class FakeWineRunner : IWineRunner
{
    public List<WineCommand> Commands { get; } = new();
    public bool FailBoot { get; set; }
    public bool SkipPrefix { get; set; }

    public Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default)
    {
        Commands.Add(command);
        if (command.DetachLog is not null) return Task.FromResult(new WineResult(0, "pid 4242"));
        if (command.Args[0] == "wineboot")
        {
            if (FailBoot) return Task.FromResult(new WineResult(1, "wineboot: something went wrong"));
            if (!SkipPrefix)
            {
                var prefix = command.Env["WINEPREFIX"];
                Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
                File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2");
            }
        }
        return Task.FromResult(new WineResult(0, $"ok: {command}"));
    }
}

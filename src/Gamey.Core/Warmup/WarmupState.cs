using System.Text.Json;

namespace Gamey.Core.Warmup;

/// <summary>What the warm-up of one bottle has done so far (warmup/state.json). Only facts about this Mac; nothing is shared.</summary>
public sealed class WarmupState
{
    public int Format { get; set; } = 1;
    /// <summary>Fingerprint of the game's version files when the shaders were last read.</summary>
    public string GameFingerprint { get; set; } = "";
    /// <summary>What the plan was made from: the blocks' stamps, what play has taught, and the plan options.</summary>
    public string PlanInputs { get; set; } = "";
    /// <summary>The driver, system and GPU the replayed pipelines were built for. A different one makes the cache stale.</summary>
    public string SystemStamp { get; set; } = "";
    /// <summary>The plan's pipelines have all been replayed (otherwise an interrupted run resumes).</summary>
    public bool ReplayDone { get; set; }
    public int PlanPipelines { get; set; }
    public int ReplayedPipelines { get; set; }
    public int Failed { get; set; }
    public int SlowAtReplay { get; set; }
    /// <summary>Size of the driver's pipeline cache for the game right after the last replay; much smaller later means it was cleaned.</summary>
    public long CacheBytes { get; set; }
    public Dictionary<string, string> Blocks { get; set; } = new();
    public string? LastRunUtc { get; set; }
    public double ReplaySeconds { get; set; }
    public string? Note { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static WarmupState Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<WarmupState>(File.ReadAllText(file)) ?? new() : new(); }
        catch (JsonException) { return new(); }          // a damaged file only means the warm-up starts over
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, file, overwrite: true);
    }
}

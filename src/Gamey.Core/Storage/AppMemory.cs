using System.Text.Json;

namespace Gamey.Core.Storage;

/// <summary>
/// Small things the app remembers between starts (app-state.json next to settings.yml): what was played last, which games were
/// installed (so the library isn't empty while the drive is unplugged) and how big they are. Losing the file loses nothing important.
/// </summary>
public sealed class AppMemory
{
    public List<string> Recent { get; set; } = new();
    public List<string> Installed { get; set; } = new();
    public List<string> Wishes { get; set; } = new();
    /// <summary>Setup recipe → the bottle Play uses, for setups with several bottles.</summary>
    public Dictionary<string, string> Bottles { get; set; } = new();
    /// <summary>Bottle → bytes, measured once in a while because counting a big folder takes long.</summary>
    public Dictionary<string, long> Sizes { get; set; } = new();
    /// <summary>When each of these was measured.</summary>
    public Dictionary<string, DateTime> Measured { get; set; } = new();
    public DateTime? RecipesChecked { get; set; }
    /// <summary>The first-time setup was finished once.</summary>
    public bool SetUp { get; set; }
    /// <summary>"I don't use Steam": the setup is complete without it.</summary>
    public bool NoSteam { get; set; }
    /// <summary>The short tours that were shown (or declined), so they come only once.</summary>
    public List<string> Toured { get; set; } = new();
    /// <summary>Show engines, hashes and settings of a version, not only what it means.</summary>
    public bool Details { get; set; }

    private string _file = "";

    public static AppMemory Load(string directory)
    {
        var file = Path.Combine(directory, "app-state.json");
        AppMemory? m = null;
        try { if (File.Exists(file)) m = JsonSerializer.Deserialize<AppMemory>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or IOException) { /* start fresh */ }
        m ??= new AppMemory();
        m._file = file;
        return m;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only a convenience */ }
    }

    /// <summary>The size is worth measuring: never done, or a week ago.</summary>
    public bool NeedsMeasuring(string bottle) => !Sizes.ContainsKey(bottle) || DateTime.UtcNow - Measured.GetValueOrDefault(bottle) > TimeSpan.FromDays(7);

    public void Measure(string bottle, long bytes)
    {
        (Sizes[bottle], Measured[bottle]) = (bytes, DateTime.UtcNow);
        Save();
    }

    /// <summary>The bottle is gone or changed a lot. The caller saves with its next change.</summary>
    public void Forget(string bottle) { Sizes.Remove(bottle); Measured.Remove(bottle); }

    public void Played(string game)
    {
        Recent.Remove(game);
        Recent.Insert(0, game);
        if (Recent.Count > 10) Recent.RemoveRange(10, Recent.Count - 10);
        Save();
    }
}

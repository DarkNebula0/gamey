namespace Gamey.Core.Bottles;

/// <summary>Every path inside one bottle folder.</summary>
public sealed record BottleLayout(string Root)
{
    public string ConfigFile => Path.Combine(Root, "bottle.yml");
    public string LockFile => Path.Combine(Root, "bottle.lock.yml");
    public string Prefix => Path.Combine(Root, "prefix");
    public string Mods => Path.Combine(Root, "mods");
    public string Snapshots => Path.Combine(Root, "snapshots");
    public string Logs => Path.Combine(Root, "logs");
    public string InitLog => Path.Combine(Logs, "init.log");
    public string DriveC => Path.Combine(Prefix, "drive_c");
    public string SystemReg => Path.Combine(Prefix, "system.reg");
}

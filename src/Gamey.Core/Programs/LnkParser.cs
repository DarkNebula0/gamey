using System.Text;

namespace Gamey.Core.Programs;

/// <summary>What a Windows shortcut (.lnk) points at.</summary>
public sealed record ShortcutInfo(string? Target, string? Arguments, string? WorkingDir, string? Name);

/// <summary>
/// Reads the parts of a Windows shell link that matter for "start this program": the target path, its arguments and the
/// working folder (MS-SHLLINK). Anything it cannot read gives null instead of an exception.
/// </summary>
public static class LnkParser
{
    public static ShortcutInfo? TryParse(byte[] data)
    {
        try { return Parse(data); }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static ShortcutInfo? Parse(byte[] d)
    {
        if (d.Length < 0x4C || BitConverter.ToUInt32(d, 0) != 0x4C) return null;
        var flags = BitConverter.ToUInt32(d, 0x14);
        bool hasIdList = (flags & 1) != 0, hasInfo = (flags & 2) != 0, hasName = (flags & 4) != 0, hasRel = (flags & 8) != 0,
             hasDir = (flags & 16) != 0, hasArgs = (flags & 32) != 0, unicode = (flags & 128) != 0;
        var pos = 0x4C;
        if (hasIdList) pos += 2 + BitConverter.ToUInt16(d, pos);

        string? target = null;
        if (hasInfo)
        {
            var start = pos;
            var size = (int)BitConverter.ToUInt32(d, start);
            var headerSize = BitConverter.ToUInt32(d, start + 4);
            var infoFlags = BitConverter.ToUInt32(d, start + 8);
            if ((infoFlags & 1) != 0)
            {
                string? local = null, suffix = null;
                if (headerSize >= 0x24)
                {
                    local = Utf16Z(d, start + (int)BitConverter.ToUInt32(d, start + 0x1C));
                    var so = (int)BitConverter.ToUInt32(d, start + 0x20);
                    suffix = so == 0 ? "" : Utf16Z(d, start + so);
                }
                if (string.IsNullOrEmpty(local))
                {
                    local = AnsiZ(d, start + (int)BitConverter.ToUInt32(d, start + 0x10));
                    suffix = AnsiZ(d, start + (int)BitConverter.ToUInt32(d, start + 0x18));
                }
                target = local + suffix;
            }
            pos = start + size;
        }

        string? Str(bool present)
        {
            if (!present) return null;
            var count = BitConverter.ToUInt16(d, pos); pos += 2;
            var bytes = unicode ? count * 2 : count;
            var s = unicode ? Encoding.Unicode.GetString(d, pos, bytes) : Encoding.Latin1.GetString(d, pos, bytes);
            pos += bytes;
            return s;
        }
        var name = Str(hasName);
        var rel = Str(hasRel);
        var dir = Str(hasDir);
        var args = Str(hasArgs);
        return new ShortcutInfo(string.IsNullOrWhiteSpace(target) ? null : target, string.IsNullOrWhiteSpace(args) ? null : args, string.IsNullOrWhiteSpace(dir) ? null : dir, name);
    }

    private static string AnsiZ(byte[] d, int at)
    {
        var end = at; while (end < d.Length && d[end] != 0) end++;
        return Encoding.Latin1.GetString(d, at, end - at);
    }

    private static string Utf16Z(byte[] d, int at)
    {
        var end = at; while (end + 1 < d.Length && (d[end] != 0 || d[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(d, at, end - at);
    }
}

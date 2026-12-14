using System.Globalization;

namespace Gamey.Core.Recipes;

/// <summary>
/// The version of a feature or patch: major.minor. A minor step is a compatible fix or addition, a major step may break a
/// game that uses it. A whole number N reads as N.0, so files written with "version: 1" keep working.
/// </summary>
public readonly record struct FixVersion(int Major, int Minor) : IComparable<FixVersion>
{
    public static implicit operator FixVersion(int major) => new(major, 0);

    public int CompareTo(FixVersion o) => Major != o.Major ? Major.CompareTo(o.Major) : Minor.CompareTo(o.Minor);
    public static bool operator <(FixVersion a, FixVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(FixVersion a, FixVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(FixVersion a, FixVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(FixVersion a, FixVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}";

    /// <summary>"1", "1.2" (and nothing else). Both parts are whole numbers; the major is at least 1.</summary>
    public static bool TryParse(string? text, out FixVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var p = text.Trim().Split('.');
        if (p.Length is < 1 or > 2 || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) || major < 1) return false;
        var minor = 0;
        if (p.Length == 2 && !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor)) return false;
        version = new FixVersion(major, minor);
        return true;
    }
}

/// <summary>
/// Which versions of a feature a recipe accepts, written like npm: "^1" or "^1.2" (the same major, at least this),
/// "1.2" or "1" (exactly this), "*" or nothing (the newest).
/// </summary>
public readonly record struct VersionRange(char Kind, FixVersion Base)
{
    public static readonly VersionRange Any = new('*', default);

    public bool Allows(FixVersion v) => Kind switch
    {
        '^' => v.Major == Base.Major && v >= Base,
        '=' => v == Base,
        _ => true,
    };

    public override string ToString() => Kind switch { '*' => "*", '=' => Base.ToString(), _ => Kind + Base.ToString() };

    public static bool TryParse(string? text, out VersionRange range)
    {
        range = Any;
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "*") return true;
        var t = text.Trim();
        var kind = t[0] == '^' ? '^' : '=';
        if (!FixVersion.TryParse(kind == '=' ? t : t[1..], out var v)) return false;
        range = new VersionRange(kind, v);
        return true;
    }
}

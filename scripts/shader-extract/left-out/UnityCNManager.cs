using System.Collections.Generic;

namespace AnimeStudio
{
    /// <summary>
    /// Written for Gamey: stands in for AnimeStudio's list of keys for games Gamey doesn't read. The original writes that list next to
    /// the program on every start, which would break the signature of Gamey.app.
    /// </summary>
    public static class UnityCNManager
    {
        public static List<List<string>> GetKeys() => new();
        public static List<List<string>> GetDefaultKeys() => new();
        public static List<List<string>> ReadJson() => new();
        public static List<List<string>> ResetJson() => new();
        public static void SetKeys(List<List<string>> keys) { }
        public static void SetKey(UnityCN.Entry entry) => UnityCN.SetKey(entry);
    }
}

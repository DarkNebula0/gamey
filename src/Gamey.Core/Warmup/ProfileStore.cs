namespace Gamey.Core.Warmup;

/// <summary>
/// What Gamey has learned from the user's own play: the pipelines the recorder saw (keys-*.tsv in the record folder, one file
/// per game process). Counted per process, so a state many sessions used ranks above one used once. Local only: nothing
/// here is shipped or shared.
/// </summary>
public sealed class ProfileStore
{
    private readonly Dictionary<PipelineKey, int> _seen = new();

    public IReadOnlyDictionary<PipelineKey, int> Keys => _seen;
    public int Files { get; private set; }

    public static ProfileStore Load(string recordDir)
    {
        var store = new ProfileStore();
        if (!Directory.Exists(recordDir)) return store;
        foreach (var file in Directory.GetFiles(recordDir, "keys-*.tsv").OrderBy(f => f, StringComparer.Ordinal))
        {
            store.Files++;
            var inFile = new HashSet<PipelineKey>();
            foreach (var line in File.ReadLines(file))
                if (PipelineKey.Parse(line) is { } k && inFile.Add(k)) store._seen[k] = store._seen.GetValueOrDefault(k) + 1;
        }
        return store;
    }

    /// <summary>A fingerprint of what has been learned (which pipelines, how often): the plan is made again when it changes.</summary>
    public string Digest()
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var (k, n) in _seen.OrderBy(x => x.Key.ToLine(), StringComparer.Ordinal))
            h.AppendData(System.Text.Encoding.UTF8.GetBytes(k.ToLine() + "#" + n + "\n"));
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>The formats and blend states seen with each pass, most used first. <paramref name="passOf"/> says which pass a shader pair belongs to.</summary>
    public Dictionary<string, List<(string Formats, string Blend)>> StatesByPass(Func<string, string, string?> passOf)
    {
        var counts = new Dictionary<string, Dictionary<(string, string), int>>();
        foreach (var (k, n) in _seen)
        {
            if (passOf(k.Vs, k.Ps) is not { } pass) continue;
            var c = counts.TryGetValue(pass, out var d) ? d : counts[pass] = new();
            c[(k.Formats, k.Blend)] = c.GetValueOrDefault((k.Formats, k.Blend)) + n;
        }
        return counts.ToDictionary(p => p.Key, p => p.Value.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Item1, StringComparer.Ordinal).ThenBy(x => x.Key.Item2, StringComparer.Ordinal).Select(x => x.Key).ToList());
    }

    /// <summary>The vertex layouts seen with each input signature, most used first. <paramref name="signatureOf"/> gives a vertex shader's signature.</summary>
    public Dictionary<string, List<string>> LayoutsBySignature(Func<string, string?> signatureOf)
    {
        var counts = new Dictionary<string, Dictionary<string, int>>();
        foreach (var (k, n) in _seen)
        {
            if (signatureOf(k.Vs) is not { } sig) continue;
            var c = counts.TryGetValue(sig, out var d) ? d : counts[sig] = new();
            c[k.Layout] = c.GetValueOrDefault(k.Layout) + n;
        }
        return counts.ToDictionary(p => p.Key, p => p.Value.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).ToList());
    }
}

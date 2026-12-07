using System.Security.Cryptography;
using Gamey.Core.Bottles;

namespace Gamey.Core.Warmup;

/// <summary>
/// The shaders of a game as Gamey keeps them: one folder per data block under &lt;bottle&gt;/warmup/assets, each with its
/// catalog and bytecode and a stamp telling which block contents and extractor build it came from.
/// </summary>
public sealed class AssetStore(string root, string scratchRoot)
{
    public const int Format = 1;
    public const long DefaultMaxBlockBytes = 2L << 30;

    public string BlockDir(string block) => Path.Combine(root, block);

    /// <summary>
    /// The blocks of a game's data folder to look at: the ones the recipe names, or else every block under the size limit (big
    /// blocks hold world data, not shaders). A block is a folder (Endfield's VFS) or, when the recipe names it, a single file
    /// (HoYoverse games keep every .blk in one folder).
    /// </summary>
    public static IReadOnlyList<string> BlocksToRead(string dataDir, IReadOnlyList<string> named, long maxBytes = DefaultMaxBlockBytes)
    {
        if (!Directory.Exists(dataDir)) return [];
        if (named.Count > 0) return named.Where(b => Directory.Exists(Path.Combine(dataDir, b)) || File.Exists(Path.Combine(dataDir, b))).ToList();
        return Directory.GetDirectories(dataDir).Where(d => Directory.EnumerateFiles(d).Sum(f => new FileInfo(f).Length) <= maxBytes)
            .Select(d => Path.GetFileName(d)).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Content of the block's index files and the extractor build: when either changes, the block is read again. A block that
    /// is a single file has no index; its name, size and time stand in (a game update rewrites the file).
    /// </summary>
    public static string StampOf(string blockDir, string extractorVersion)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(System.Text.Encoding.UTF8.GetBytes($"format {Format}\nextractor {extractorVersion}\n"));
        if (File.Exists(blockDir))
        {
            var info = new FileInfo(blockDir);
            h.AppendData(System.Text.Encoding.UTF8.GetBytes($"{info.Name}\n{info.Length}\n{info.LastWriteTimeUtc.Ticks}\n"));
            return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
        }
        foreach (var f in Directory.GetFiles(blockDir, "*.blc").OrderBy(f => f, StringComparer.Ordinal))
        {
            h.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(f) + "\n"));
            h.AppendData(File.ReadAllBytes(f));
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    public bool IsCurrent(string block, string stamp) =>
        File.Exists(Path.Combine(BlockDir(block), AssetCatalog.CatalogFile)) && File.Exists(Path.Combine(BlockDir(block), "stamp")) && File.ReadAllText(Path.Combine(BlockDir(block), "stamp")).Trim() == stamp;

    /// <summary>Reads one block with the extractor, stores its catalog and bytecode, deletes the scratch output. Returns how many shader pairs the block holds.</summary>
    public async Task<int> IngestAsync(ShaderExtractor extractor, string dataDir, string block, string game, string stamp, CancellationToken ct)
    {
        var scratch = Path.Combine(scratchRoot, block);
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        try
        {
            var shaders = await extractor.ExtractBlockAsync(Path.Combine(dataDir, block), scratch, game, ct).ConfigureAwait(false);
            var catalog = new AssetCatalog();
            if (shaders > 0) catalog.Scan(scratch, ct);
            var dir = BlockDir(block);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            catalog.Save(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "stamp"), stamp + "\n", ct).ConfigureAwait(false);
            return catalog.Pairs.Count;
        }
        finally { try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); } catch (IOException) { /* cleaned on the next run */ } }
    }

    /// <summary>Removes stored blocks that are no longer wanted (the game dropped one in an update).</summary>
    public void Forget(IEnumerable<string> keep)
    {
        if (!Directory.Exists(root)) return;
        var keepSet = keep.ToHashSet(StringComparer.Ordinal);
        foreach (var d in Directory.GetDirectories(root)) if (!keepSet.Contains(Path.GetFileName(d))) Directory.Delete(d, true);
    }
}

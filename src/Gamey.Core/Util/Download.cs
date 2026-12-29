using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Gamey.Core.Util;

/// <summary>A download problem the user can understand.</summary>
public class DownloadException(string message) : Exception(message);

public static class Hashing
{
    public static string Sha256File(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// <summary>sha256 of a text as UTF-8 (how an inline patch, diff: |, is pinned).</summary>
    public static string Sha256Text(string text) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

public static class Downloader
{
    /// <summary>
    /// Official mirrors of servers that are often busy or unreachable. They are here and not in the recipes, because an engine's
    /// addresses are part of its fingerprint: another address there would make everybody build the engine again.
    /// </summary>
    private static readonly (string Server, string[] Mirrors)[] Known =
    [
        ("https://ftp.gnu.org/gnu/", ["https://ftpmirror.gnu.org/gnu/", "https://mirrors.kernel.org/gnu/"]),
        ("https://download.savannah.gnu.org/releases/", ["https://download-mirror.savannah.gnu.org/releases/"]),
    ];

    /// <summary>Where a file can come from, the recipe's own address first. Mirrors only for a file with a checksum.</summary>
    public static IReadOnlyList<string> Sources(string url, string? sha256) =>
        sha256 is null ? [url] : [url, .. Known.Where(k => url.StartsWith(k.Server, StringComparison.Ordinal)).SelectMany(k => k.Mirrors.Select(m => m + url[k.Server.Length..]))];

    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="dest"/>, resuming a partial file, and checks the sha256
    /// when one is given. A file already in place with the right hash is reused. http(s) and file:// are supported.
    /// When a server can't be reached, its mirrors are tried, and then all of them once more.
    /// </summary>
    public static Task<string> DownloadAsync(string url, string dest, string? sha256, Action<long, long?>? progress = null, CancellationToken ct = default) =>
        DownloadAsync(Sources(url, sha256), dest, sha256, progress, ct);

    /// <summary>The same with the addresses to try, in order.</summary>
    public static async Task<string> DownloadAsync(IReadOnlyList<string> sources, string dest, string? sha256, Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dest))!);
        if (File.Exists(dest) && (sha256 is null || Hashing.Sha256File(dest) == sha256)) return dest;

        DownloadException? first = null;
        var left = sources.ToList();
        for (var round = 0; round < 2 && left.Count > 0; round++)
        {
            if (round > 0) await Task.Delay(TimeSpan.FromSeconds(2), ct);
            foreach (var url in left.ToList())
            {
                try
                {
                    await GetAsync(url, dest, sha256, progress, ct);
                    return dest;
                }
                catch (DownloadException ex)
                {
                    first ??= ex;
                    if (ex is not UnreachableException) left.Remove(url);   // it answered: asking again changes nothing
                }
            }
        }
        throw first is UnreachableException ? new DownloadException($"{first.Message}\nCheck your internet connection and try again. What is already done is kept.") : first!;
    }

    /// <summary>The server couldn't be reached, or the connection broke: worth another try.</summary>
    private sealed class UnreachableException(string message) : DownloadException(message);

    private static async Task GetAsync(string url, string dest, string? sha256, Action<long, long?>? progress, CancellationToken ct)
    {
        var part = dest + ".part";
        if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(new Uri(url).LocalPath, part, overwrite: true);
        }
        else
        {
            await FetchAsync(url, part, progress, ct);
        }

        if (sha256 is not null)
        {
            var actual = Hashing.Sha256File(part);
            if (actual != sha256)
            {
                File.Delete(part);
                throw new DownloadException(
                    $"The file from {url} isn't the one this recipe expects.\n  expected sha256: {sha256}\n  got:             {actual}\n" +
                    "The publisher may have replaced the file with a newer version. If you trust the new file, update the sha256 in the recipe.");
            }
        }
        File.Move(part, dest, overwrite: true);
    }

    private static async Task FetchAsync(string url, string part, Action<long, long?>? progress, CancellationToken ct)
    {
        // No limit for the whole download, but one for silence.
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Heard() => quiet.CancelAfter(TimeSpan.FromSeconds(60));
        Heard();
        try { await FetchAsync(url, part, progress, Heard, quiet.Token); }
        catch (HttpRequestException ex) { throw new UnreachableException($"Couldn't download {url}: {ex.Message}"); }
        catch (HttpIOException ex) { throw new UnreachableException($"Couldn't download {url}: the connection broke ({ex.Message})"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UnreachableException($"Couldn't download {url}: the server doesn't answer."); }
    }

    private static async Task FetchAsync(string url, string part, Action<long, long?>? progress, Action heard, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0) return;   // already complete
        if (!resp.IsSuccessStatusCode)
        {
            var answer = $"Couldn't download {url}: the server answered {(int)resp.StatusCode} {resp.ReasonPhrase}.";
            throw (int)resp.StatusCode is >= 500 or 429 ? new UnreachableException(answer) : new DownloadException(answer);
        }

        var resumed = resp.StatusCode == HttpStatusCode.PartialContent;
        if (!resumed) have = 0;                                  // server ignored the range: start over
        var total = resp.Content.Headers.ContentLength is { } len ? len + have : (long?)null;

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write);
        var buf = new byte[1 << 16];
        int n; var done = have;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            heard();
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            progress?.Invoke(done, total);
        }
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Gamey.Core.Util;

/// <summary>A download problem the user can understand.</summary>
public sealed class DownloadException(string message) : Exception(message);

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
    /// Downloads <paramref name="url"/> to <paramref name="dest"/>, resuming a partial file, and checks the sha256
    /// when one is given. A file already in place with the right hash is reused. http(s) and file:// are supported.
    /// </summary>
    public static async Task<string> DownloadAsync(string url, string dest, string? sha256, Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dest))!);
        if (File.Exists(dest) && (sha256 is null || Hashing.Sha256File(dest) == sha256)) return dest;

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
        return dest;
    }

    private static async Task FetchAsync(string url, string part, Action<long, long?>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);

        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException ex) { throw new DownloadException($"Couldn't download {url}: {ex.Message}"); }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0) return;   // already complete
            if (!resp.IsSuccessStatusCode) throw new DownloadException($"Couldn't download {url}: the server answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");

            var resumed = resp.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed) have = 0;                                  // server ignored the range: start over
            var total = resp.Content.Headers.ContentLength is { } len ? len + have : (long?)null;

            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buf = new byte[1 << 16];
            int n; var done = have;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                progress?.Invoke(done, total);
            }
        }
    }
}

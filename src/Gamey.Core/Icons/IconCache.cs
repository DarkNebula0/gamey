using System.Security.Cryptography;

namespace Gamey.Core.Icons;

/// <summary>
/// Gets the bytes of an icon. Files and data: URIs are read directly; https links are downloaded once into
/// &lt;home&gt;/cache/icons. Nothing is fetched until <see cref="LoadAsync"/> is called (never from the UI thread or at startup),
/// and every failure returns null so the caller can show a fallback.
/// </summary>
public sealed class IconCache
{
    private readonly string _dir;
    private readonly Func<string, CancellationToken, Task<byte[]?>> _fetch;

    public IconCache(string home, Func<string, CancellationToken, Task<byte[]?>>? fetch = null)
    {
        _dir = Path.Combine(home, "cache", "icons");
        _fetch = fetch ?? DefaultFetch;
    }

    public async Task<byte[]?> LoadAsync(string? icon, string? sha256, string recipeFile, CancellationToken ct = default)
    {
        var src = IconSource.Classify(icon);
        byte[]? bytes = null;
        try
        {
            switch (src.Kind)
            {
                case IconKind.File:
                    if (IconSource.ResolveFile(src.Value, recipeFile) is { } path && File.Exists(path))
                    {
                        var info = new FileInfo(path);
                        if (info.Length is > 0 and <= IconSource.MaxBytes) bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                    }
                    break;
                case IconKind.DataUri:
                    bytes = IconSource.DecodeDataUri(src.Value);
                    break;
                case IconKind.Url:
                    var cached = Path.Combine(_dir, Hash(src.Value) + ".bin");
                    if (File.Exists(cached)) bytes = await File.ReadAllBytesAsync(cached, ct).ConfigureAwait(false);
                    if (bytes is null || !Matches(bytes, sha256))
                    {
                        bytes = await _fetch(src.Value, ct).ConfigureAwait(false);
                        if (bytes is { Length: > 0 and <= IconSource.MaxBytes } && Matches(bytes, sha256))
                        {
                            Directory.CreateDirectory(_dir);
                            await File.WriteAllBytesAsync(cached, bytes, ct).ConfigureAwait(false);
                        }
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested) throw;
            return null;
        }
        if (bytes is null || bytes.Length == 0 || bytes.Length > IconSource.MaxBytes) return null;
        return Matches(bytes, sha256) ? bytes : null;
    }

    private static bool Matches(byte[] bytes, string? sha256) =>
        string.IsNullOrWhiteSpace(sha256) || Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static async Task<byte[]?> DefaultFetch(string url, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Gamey");
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        if (resp.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return null;
        if (resp.Content.Headers.ContentLength > IconSource.MaxBytes) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > IconSource.MaxBytes) return null;
        }
        return ms.ToArray();
    }
}

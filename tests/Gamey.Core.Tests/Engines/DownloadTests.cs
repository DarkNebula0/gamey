using System.Net;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Engines;

/// <summary>The downloader against a tiny local HTTP server that supports Range requests.</summary>
public sealed class DownloadTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-dl").FullName;
    private readonly HttpListener _listener = new();
    private readonly byte[] _content = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 31 % 251)).ToArray();
    private int _requests;
    private readonly string _url;

    public DownloadTests()
    {
        var port = new Random().Next(20000, 40000);
        _url = $"http://127.0.0.1:{port}/file.bin";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                Interlocked.Increment(ref _requests);
                if (c.Request.Url!.AbsolutePath == "/missing") { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                if (c.Request.Url!.AbsolutePath == "/busy-once" && _requests == 1) { c.Response.StatusCode = 503; c.Response.Close(); continue; }
                var from = 0L;
                var range = c.Request.Headers["Range"];
                if (range is not null && range.StartsWith("bytes=")) from = long.Parse(range["bytes=".Length..].TrimEnd('-'));
                if (from >= _content.Length) { c.Response.StatusCode = 416; c.Response.Close(); continue; }
                c.Response.StatusCode = from > 0 ? 206 : 200;
                c.Response.ContentLength64 = _content.Length - from;
                await c.Response.OutputStream.WriteAsync(_content.AsMemory((int)from));
                c.Response.Close();
            }
        });
    }

    public void Dispose() { _listener.Stop(); Directory.Delete(_dir, true); }

    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    [Fact]
    public async Task Downloads_and_verifies()
    {
        var dest = Path.Combine(_dir, "a", "file.bin");
        long lastDone = 0;
        await Downloader.DownloadAsync(_url, dest, Sha(_content), (done, total) => lastDone = done);
        Assert.Equal(_content, File.ReadAllBytes(dest));
        Assert.Equal(_content.Length, lastDone);
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task A_verified_file_is_not_downloaded_again()
    {
        var dest = Path.Combine(_dir, "file.bin");
        await Downloader.DownloadAsync(_url, dest, Sha(_content));
        var before = _requests;
        await Downloader.DownloadAsync(_url, dest, Sha(_content));
        Assert.Equal(before, _requests);
    }

    [Fact]
    public async Task A_partial_download_is_resumed()
    {
        var dest = Path.Combine(_dir, "file.bin");
        File.WriteAllBytes(dest + ".part", _content[..100_000]);
        await Downloader.DownloadAsync(_url, dest, Sha(_content));
        Assert.Equal(_content, File.ReadAllBytes(dest));
    }

    [Fact]
    public async Task Wrong_hash_is_refused_with_a_clear_message_and_leaves_no_file()
    {
        var dest = Path.Combine(_dir, "file.bin");
        var ex = await Assert.ThrowsAsync<DownloadException>(() => Downloader.DownloadAsync(_url, dest, new string('a', 64)));
        Assert.Contains("isn't the one this recipe expects", ex.Message);
        Assert.Contains("replaced the file", ex.Message);
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task When_a_server_cant_be_reached_the_next_one_is_used()
    {
        var dest = Path.Combine(_dir, "file.bin");
        await Downloader.DownloadAsync(["http://127.0.0.1:9/file.bin", _url.Replace("file.bin", "missing"), _url], dest, Sha(_content));
        Assert.Equal(_content, File.ReadAllBytes(dest));
    }

    [Fact]
    public async Task A_server_that_is_busy_for_a_moment_is_asked_again()
    {
        var dest = Path.Combine(_dir, "file.bin");
        await Downloader.DownloadAsync(_url.Replace("file.bin", "busy-once"), dest, Sha(_content));
        Assert.Equal(_content, File.ReadAllBytes(dest));
    }

    [Fact]
    public void Gnu_files_have_mirrors_but_only_with_a_checksum()
    {
        const string url = "https://ftp.gnu.org/gnu/bison/bison-3.8.2.tar.xz";
        Assert.Equal([url, "https://ftpmirror.gnu.org/gnu/bison/bison-3.8.2.tar.xz", "https://mirrors.kernel.org/gnu/bison/bison-3.8.2.tar.xz"], Downloader.Sources(url, new string('a', 64)));
        Assert.Equal([url], Downloader.Sources(url, null));
        Assert.Equal([_url], Downloader.Sources(_url, "abc"));
    }

    [Fact]
    public async Task Server_errors_are_readable()
    {
        var ex = await Assert.ThrowsAsync<DownloadException>(() => Downloader.DownloadAsync(_url.Replace("file.bin", "missing"), Path.Combine(_dir, "x.bin"), null));
        Assert.Contains("the server answered 404", ex.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "x.bin")));
    }

    [Fact]
    public async Task Unreachable_server_is_readable()
    {
        var ex = await Assert.ThrowsAsync<DownloadException>(() => Downloader.DownloadAsync("http://127.0.0.1:9/nothing", Path.Combine(_dir, "y.bin"), null));
        Assert.Contains("Couldn't download", ex.Message);
    }
}

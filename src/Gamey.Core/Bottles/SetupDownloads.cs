using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>Fetches the files a recipe's "download" setup steps ask for into the storage's downloads folder, checking each hash.</summary>
public static class SetupDownloads
{
    public static string DownloadsDir(string home) => Path.Combine(home, "downloads");

    public static async Task<IReadOnlyList<(DownloadStep Step, string Path)>> FetchAsync(
        string home, IEnumerable<DownloadStep> steps, Action<DownloadStep, long, long?>? progress = null, CancellationToken ct = default)
    {
        var done = new List<(DownloadStep, string)>();
        foreach (var step in steps)
        {
            var dest = Path.Combine(DownloadsDir(home), step.As);
            await Downloader.DownloadAsync(step.Url, dest, string.IsNullOrWhiteSpace(step.Sha256) ? null : step.Sha256,
                progress is null ? null : (d, t) => progress(step, d, t), ct);
            done.Add((step, dest));
        }
        return done;
    }
}

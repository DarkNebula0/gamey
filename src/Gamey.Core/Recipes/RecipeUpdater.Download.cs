using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Recipes;

/// <summary>
/// The recipes without git: a new Mac gets git only with Apple's Command Line Tools, and the list of games has to be there
/// before. So the first copy is GitHub's archive of the branch; as soon as there is a git, a clone takes its place
/// (<see cref="WantsClone"/>), which also brings the history the tested versions are read from.
/// </summary>
public sealed partial class RecipeUpdater
{
    private const string CopyFile = ".gamey-copy";
    private const long MostBytes = 200_000_000;   // the recipes are about 1 MB; this only stops something that isn't them

    [GeneratedRegex(@"^https://github\.com/(?<repo>[\w.-]+/[\w.-]+?)(\.git)?/?$")]
    private static partial Regex GitHubAddress();

    private static readonly HttpClient SharedHttp = NewHttp(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });

    private static HttpClient NewHttp(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Gamey");
        return http;
    }

    /// <summary>A copy made without git: the commit it is from, what its files were like then, and whose it is. Null for a clone or nothing.</summary>
    private (string Commit, string Files, string Source, string Branch)? Copy
    {
        get
        {
            var file = Path.Combine(_repo, CopyFile);
            return !HasClone && File.Exists(file) && File.ReadAllLines(file) is [var commit, var files, var source, var branch, ..] ? (commit, files, source, branch) : null;
        }
    }

    public bool HasRecipes => Directory.Exists(RecipesDir);
    /// <summary>The short commit of a copy made without git, or null.</summary>
    public string? CopyCommit => Copy is { Commit.Length: >= 7 } c ? c.Commit[..7] : null;
    /// <summary>There is a git now, so the plain copy can become a clone.</summary>
    public bool WantsClone => HasRecipes && !HasClone && _git() is not null;

    private static string RepoOnGitHub(string source) => GitHubAddress().Match(source) is { Success: true } m ? m.Groups["repo"].Value
        : throw new BottleException("Recipes from this address need git, which comes with Apple's Command Line Tools. Without them only an address like https://github.com/<name>/<repository> works.");

    /// <summary>The commit a branch is at, asked the way git asks (so there is no limit on how often).</summary>
    private async Task<string> RemoteCommitAsync(string source, string branch, CancellationToken ct)
    {
        var repo = RepoOnGitHub(source);
        var refs = await GetAsync(source, $"https://github.com/{repo}.git/info/refs?service=git-upload-pack", async s => { using var r = new StreamReader(s); return await r.ReadToEndAsync(ct).ConfigureAwait(false); }, ct).ConfigureAwait(false);
        return Regex.Match(refs, $@"(?<sha>[0-9a-f]{{40}}) refs/heads/{Regex.Escape(branch)}\n") is { Success: true } m ? m.Groups["sha"].Value
            : throw new BottleException($"The recipes at {source} have no branch '{branch}'.");
    }

    private async Task<T> GetAsync<T>(string source, string url, Func<Stream, Task<T>> read, CancellationToken ct)
    {
        try
        {
            using var answer = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new BottleException($"There are no public recipes at {source}.");
            if (!answer.IsSuccessStatusCode) throw new BottleException($"{new Uri(url).Host} doesn't answer as expected right now ({(int)answer.StatusCode}). Try again later.");
            await using var body = await answer.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await read(body).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new BottleException("The recipes couldn't be downloaded. Check your internet connection and try again.");
        }
    }

    private async Task<RecipeUpdate> DownloadAsync(string source, string branch, bool same, CancellationToken ct)
    {
        var repo = RepoOnGitHub(source);
        var temp = TempRepo();
        try
        {
            var commit = await GetAsync(source, $"https://codeload.github.com/{repo}/tar.gz/refs/heads/{Uri.EscapeDataString(branch).Replace("%2F", "/")}", s => UnpackAsync(s, temp, ct), ct).ConfigureAwait(false);
            if (!Directory.Exists(Path.Combine(temp, "recipes"))) throw NoRecipesIn(source);
            var (before, after) = (Hashes(RecipesDir), Hashes(Path.Combine(temp, "recipes")));
            await File.WriteAllLinesAsync(Path.Combine(temp, CopyFile), [commit, Fingerprint(after), source, branch], ct).ConfigureAwait(false);
            var first = !HasRecipes || !same;
            var kept = TakePlace(temp, await EditedAsync(ct).ConfigureAwait(false));
            string[] Of(IEnumerable<string> files) => files.Select(f => "recipes/" + f).Order(StringComparer.Ordinal).ToArray();
            return first ? new RecipeUpdate(true, [], [], []) { KeptAside = kept }
                : new RecipeUpdate(false, Of(after.Keys.Except(before.Keys)), Of(after.Where(f => before.TryGetValue(f.Key, out var h) && h != f.Value).Select(f => f.Key)), Of(before.Keys.Except(after.Keys))) { KeptAside = kept };
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    /// <summary>Only the recipes folder of GitHub's archive (everything in it is below one folder). Returns the commit, which git writes into the archive.</summary>
    private static async Task<string> UnpackAsync(Stream archive, string to, CancellationToken ct)
    {
        var (commit, total) = ("", 0L);
        await using var plain = new GZipStream(archive, CompressionMode.Decompress);
        await using var tar = new TarReader(plain);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (entry is PaxGlobalExtendedAttributesTarEntry global) { commit = global.GlobalExtendedAttributes.GetValueOrDefault("comment", ""); continue; }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;   // no links: nothing may point out of the folder
            var parts = entry.Name.Split('/');
            if (parts.Length < 3 || parts[1] != "recipes" || parts.Any(p => p is "" or "." or "..")) continue;
            if ((total += entry.Length) > MostBytes) throw new BottleException("The recipes are much bigger than they can be, so Gamey stopped.");
            var file = Path.Combine([to, .. parts.Skip(1)]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using var target = File.Create(file);
            if (entry.DataStream is { } data) await data.CopyToAsync(target, ct).ConfigureAwait(false);
        }
        return commit;
    }

    private string TempRepo()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_repo)!);
        return $"{_repo}.{Guid.NewGuid():N}.new";
    }

    private static BottleException NoRecipesIn(string source) => new($"{source} has no recipes/ folder. Is it the Gamey repository?");

    /// <summary>
    /// Puts a finished new copy where the old one is, so there is never half a copy. One with work of your own in it is kept
    /// next to the new one, and its place is returned.
    /// </summary>
    private string? TakePlace(string fresh, bool edited)
    {
        string? kept = null;
        if (Directory.Exists(_repo))
        {
            var old = edited ? $"{_repo}-edited-{DateTime.Now:yyyyMMdd-HHmmss}" : $"{_repo}.{Guid.NewGuid():N}.old";
            Directory.Move(_repo, old);
            try { Directory.Move(fresh, _repo); }
            catch { Directory.Move(old, _repo); throw; }
            if (edited) kept = old; else Directory.Delete(old, true);
        }
        else Directory.Move(fresh, _repo);
        return kept;
    }

    private static Dictionary<string, string> Hashes(string dir) => !Directory.Exists(dir) ? []
        : Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != ".DS_Store")
            .ToDictionary(f => Path.GetRelativePath(dir, f), f => Hashing.Sha256File(f));

    private static string Fingerprint(Dictionary<string, string> files) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + " " + f.Value)))));
}

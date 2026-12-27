using System.Text.RegularExpressions;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

public enum PatchStatus { Ok, Failed, Skipped }

public sealed record PatchCheckResult(string Patch, string RequestedBy, PatchStatus Status, string? Error);

/// <summary>
/// Everything for working with an engine's source and patches: fetch the base and patch files (checked by hash),
/// check that the whole series applies, open it as a git workspace for editing, and export edited patches back.
/// </summary>
public sealed class PatchTools
{
    private const string Git = "/usr/bin/git";
    private readonly string _home;

    public PatchTools(string home) => _home = home;

    public string DownloadsDir => Path.Combine(_home, "downloads");
    public string WorkDir => Path.Combine(_home, "work");

    // ---------------------------------------------------------------- fetching

    /// <summary>Downloads the engine's base source (reusing a verified copy). Returns the path and the sha256 it really has.</summary>
    public async Task<(string Path, string Sha256)> FetchBaseAsync(EngineDefinition engine, Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        var b = engine.Base ?? throw new BottleException("This engine has no base source.");
        var name = System.IO.Path.GetFileName(new Uri(b.Url!).LocalPath);
        var dest = System.IO.Path.Combine(DownloadsDir, name);
        await Downloader.DownloadAsync(b.Url!, dest, string.IsNullOrWhiteSpace(b.Sha256) ? null : b.Sha256, progress, ct);
        return (dest, Hashing.Sha256File(dest));
    }

    /// <summary>The patch as a local file whose hash matches the recipe.</summary>
    public async Task<string> FetchPatchAsync(PatchDefinition patch, CancellationToken ct = default)
    {
        var src = patch.Source ?? throw new BottleException($"Patch '{patch.Id}' has no source.");
        if (!string.IsNullOrWhiteSpace(src.File))
        {
            var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(patch.FilePath)!, src.File));
            if (!File.Exists(file)) throw new BottleException($"The patch file for '{patch.Id}' is missing: {file}");
            var actual = Hashing.Sha256File(file);
            if (actual != src.Sha256)
                throw new BottleException($"The patch file for '{patch.Id}' has changed since it was pinned.\n  expected sha256: {src.Sha256}\n  got:             {actual}\n" +
                                          $"If you edited it on purpose, put the new sha256 into {System.IO.Path.GetFileName(patch.FilePath)}.");
            return file;
        }
        var dest = System.IO.Path.Combine(DownloadsDir, "patches", $"{patch.Id}-{src.Sha256![..12]}.patch");
        if (src.Diff is { } diff)
        {
            if (Hashing.Sha256Text(diff) != src.Sha256)
                throw new BottleException($"The patch text of '{patch.Id}' has changed since it was pinned.\n  expected sha256: {src.Sha256}\n  got:             {Hashing.Sha256Text(diff)}");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            await File.WriteAllTextAsync(dest, diff, ct);
            return dest;
        }
        await Downloader.DownloadAsync(src.Url!, dest, src.Sha256, null, ct);
        return dest;
    }

    // ---------------------------------------------------------------- source tree

    /// <summary>Extracts the engine's subtree from the downloaded archive into <paramref name="dest"/>.</summary>
    public static async Task ExtractBaseAsync(string archive, string? subtree, string dest, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dest);
        var args = new List<string> { "-xf", archive, "-C", dest };   // -xf lets tar recognise .gz and .xz itself
        if (!string.IsNullOrWhiteSpace(subtree))
        {
            var trimmed = subtree.Trim('/');
            args.Add($"--strip-components={trimmed.Split('/').Length}");
            args.Add(trimmed);
        }
        var r = await Proc.RunAsync("/usr/bin/tar", args, ct: ct);
        if (!r.Ok) throw new BottleException($"Couldn't unpack the source archive: {r.Tail(3)}");
        if (!Directory.EnumerateFileSystemEntries(dest).Any())
            throw new BottleException($"The archive has no folder '{subtree}'. Check 'subtree' in the engine file.");
        TouchTree(dest, DateTime.UtcNow);
    }

    /// <summary>
    /// tar keeps the archive's file times (months old), but the build folder is shared between engines: an object built
    /// from a patched file would look newer than the unpatched file that replaces it, and make would keep it (Petit
    /// Planet's engine linked Endfield's ntoskrnl objects). One time for every file makes all of them newer than any old
    /// object without making one source file newer than another, so no generated file (configure, …) is rebuilt.
    /// The compiler cache still compares contents, so unchanged files aren't compiled again.
    /// </summary>
    internal static void TouchTree(string dir, DateTime utc)
    {
        foreach (var path in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null) continue;   // a link's time is its target's; dangling ones would throw
            info.LastWriteTimeUtc = utc;
        }
    }

    public static async Task<ProcResult> ApplyAsync(string tree, string patchFile, int strip, CancellationToken ct = default) =>
        await Proc.RunAsync(Git, ["apply", "--whitespace=nowarn", $"-p{strip}", patchFile], tree, ct: ct);

    /// <summary>
    /// Applies the series, in order, to a fresh copy of the base source and reports each patch.
    /// After the first failure the rest are marked skipped (they build on the failed one).
    /// </summary>
    public async Task<List<PatchCheckResult>> CheckAsync(EngineDefinition engine, IReadOnlyList<ResolvedPatch> series, string archive, CancellationToken ct = default)
    {
        var tree = System.IO.Path.Combine(WorkDir, "check-" + Guid.NewGuid().ToString("N")[..8]);
        var results = new List<PatchCheckResult>();
        try
        {
            await ExtractBaseAsync(archive, engine.Base?.Subtree, tree, ct);
            var failed = false;
            foreach (var p in series)
            {
                if (failed) { results.Add(new(p.Name, p.RequestedBy, PatchStatus.Skipped, "Not tried: an earlier patch didn't apply.")); continue; }
                string file;
                try { file = await FetchPatchAsync(p.Def, ct); }
                catch (Exception ex) when (ex is BottleException or DownloadException)
                {
                    results.Add(new(p.Name, p.RequestedBy, PatchStatus.Failed, ex.Message));
                    failed = true;
                    continue;
                }
                var r = await ApplyAsync(tree, file, p.Def.Source!.Strip, ct);
                if (r.Ok) results.Add(new(p.Name, p.RequestedBy, PatchStatus.Ok, null));
                else { results.Add(new(p.Name, p.RequestedBy, PatchStatus.Failed, r.Tail(8))); failed = true; }
            }
        }
        finally { if (Directory.Exists(tree)) Directory.Delete(tree, recursive: true); }
        return results;
    }

    // ---------------------------------------------------------------- workspace + export

    private static IReadOnlyList<string> GitArgs(params string[] args) =>
        ["-c", "user.name=Gamey", "-c", "user.email=gamey@localhost", "-c", "commit.gpgsign=false", .. args];

    /// <summary>
    /// Makes a git repository of the base source with one commit per patch (message "[patch: name]"), ready to be edited
    /// with normal git tools. Returns the folder.
    /// </summary>
    public async Task<string> CreateWorkspaceAsync(EngineDefinition engine, IReadOnlyList<ResolvedPatch> series, string archive, string dir, CancellationToken ct = default)
    {
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            throw new BottleException($"The folder {dir} isn't empty. Choose a new folder for the workspace.");
        await ExtractBaseAsync(archive, engine.Base?.Subtree, dir, ct);

        async Task Run(params string[] args)
        {
            var r = await Proc.RunAsync(Git, GitArgs(args), dir, ct: ct);
            if (!r.Ok) throw new BottleException($"git {args[0]} failed: {r.Tail(4)}");
        }
        await Run("init", "-q", "-b", "gamey-work");
        await Run("add", "-A");
        await Run("commit", "-q", "-m", $"base: {engine.Base?.Id}");
        foreach (var p in series)
        {
            var file = await FetchPatchAsync(p.Def, ct);
            var r = await ApplyAsync(dir, file, p.Def.Source!.Strip, ct);
            if (!r.Ok) throw new BottleException($"The patch '{p.Name}' doesn't apply (requested by {p.RequestedBy}):\n{r.Tail(8)}");
            await Run("add", "-A");
            await Run("commit", "-q", "-m", $"[patch: {p.Name}]");
        }
        return dir;
    }

    /// <summary>A workspace for editing one patch: where it is, and the files the patch changes (relative to it).</summary>
    public sealed record EditWorkspace(string Dir, string Patch, IReadOnlyList<string> Files, bool Reused);

    /// <summary>
    /// The workspace `gamey patch edit` opens: the base source, the patches this one must come after (one commit each),
    /// then this patch as the last commit, so its files can be edited and the commit amended and exported again. Kept in
    /// &lt;home&gt;/work/patch-edit/&lt;patch&gt; and reused while the patch and those before it are unchanged.
    /// </summary>
    public async Task<EditWorkspace> EditWorkspaceAsync(EngineDefinition engine, IReadOnlyList<ResolvedPatch> series, Action<string>? status = null, CancellationToken ct = default)
    {
        var target = series[^1];
        var dir = System.IO.Path.Combine(WorkDir, "patch-edit", target.Name);
        var stamp = string.Join("\n", series.Select(p => $"{p.Name} {p.Def.Source?.Sha256}").Prepend($"base {engine.Base?.Sha256}"));
        var marker = System.IO.Path.Combine(dir, ".git", "gamey-patch-edit");
        var reused = File.Exists(marker) && (await File.ReadAllTextAsync(marker, ct)).TrimEnd() == stamp;
        if (!reused)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            status?.Invoke("Getting the engine's source…");
            var (archive, _) = await FetchBaseAsync(engine, null, ct);
            status?.Invoke($"Unpacking the source and applying {series.Count} patch(es)…");
            await CreateWorkspaceAsync(engine, series, archive, dir, ct);
            await File.WriteAllTextAsync(marker, stamp, ct);
        }
        var files = await Proc.RunAsync(Git, ["diff", "--name-only", "HEAD^", "HEAD"], dir, ct: ct);
        if (!files.Ok) throw new BottleException($"git diff failed: {files.Tail(3)}");
        return new EditWorkspace(dir, target.Name, files.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries), reused);
    }

    /// <summary>
    /// Takes edits in an edit workspace into its last commit (the patch), so <see cref="ExportAsync"/> sees them. Returns
    /// false when no file was changed: then the patch must stay byte for byte as it is (git would write the same change
    /// in its own format, which changes the sha256 and so the engine's fingerprint).
    /// </summary>
    public async Task<bool> AmendAsync(string workspace, string patch, CancellationToken ct = default)
    {
        var head = await Proc.RunAsync(Git, ["log", "-1", "--format=%s"], workspace, ct: ct);
        if (head.Stdout.Trim() != $"[patch: {patch}]") throw new BottleException($"The workspace's last commit isn't the patch '{patch}'. Open it again with  gamey patch edit {patch}.");
        var status = await Proc.RunAsync(Git, ["status", "--porcelain"], workspace, ct: ct);
        if (status.Ok && status.Stdout.Trim().Length == 0) return false;
        foreach (var args in new[] { new[] { "add", "-A" }, ["commit", "-q", "--amend", "--no-edit", "--allow-empty"] })
        {
            var r = await Proc.RunAsync(Git, GitArgs(args), workspace, ct: ct);
            if (!r.Ok) throw new BottleException($"git {args[0]} failed: {r.Tail(4)}");
        }
        return true;
    }

    /// <summary>
    /// `gamey patch save`: the edits made in a patch's edit workspace become the patch again. Returns the file written and the new sha256, or null
    /// when nothing was changed. The workspace then matches the new patch, and its marker says so, so the next edit reuses it.
    /// </summary>
    public async Task<(string File, string? Sha256)?> SaveEditAsync(string workspace, PatchDefinition patch, CancellationToken ct = default)
    {
        if (!await AmendAsync(workspace, patch.Id, ct)) return null;
        var written = await ExportAsync(workspace, patch, ct);
        var sha = PatchDefinition.Load(patch.FilePath).Source?.Sha256;
        var marker = System.IO.Path.Combine(workspace, ".git", "gamey-patch-edit");
        if (File.Exists(marker))
            await File.WriteAllLinesAsync(marker, (await File.ReadAllLinesAsync(marker, ct)).Select(l => l.StartsWith(patch.Id + " ") ? $"{patch.Id} {sha}" : l), ct);
        return (written, sha);
    }

    /// <summary>
    /// Writes the patch's commit in the workspace back to a patch file next to its YAML and updates the pinned hash.
    /// A patch that came from a URL becomes a local file patch.
    /// </summary>
    public async Task<string> ExportAsync(string workspace, PatchDefinition patch, CancellationToken ct = default)
    {
        var find = await Proc.RunAsync(Git, ["log", "--format=%H", "--fixed-strings", $"--grep=[patch: {patch.Id}]", "-n", "1"], workspace, ct: ct);
        var commit = find.Stdout.Trim();
        if (!find.Ok || commit.Length == 0)
            throw new BottleException($"The workspace has no commit '[patch: {patch.Id}]'. Make the workspace with 'gamey patch workspace' first.");

        var diff = await Proc.RunAsync(Git, ["diff", "--binary", "--no-color", "--no-ext-diff", $"{commit}^", commit], workspace, ct: ct);
        if (!diff.Ok) throw new BottleException($"git diff failed: {diff.Tail(3)}");

        if (patch.Source?.Diff is not null) return await ExportInlineAsync(patch, diff.Stdout, ct);

        var dir = System.IO.Path.GetDirectoryName(patch.FilePath)!;
        var fileName = patch.Source?.File ?? patch.Id + ".patch";
        var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, fileName));
        await File.WriteAllTextAsync(target, diff.Stdout, ct);
        var sha = Hashing.Sha256File(target);

        var yaml = await File.ReadAllTextAsync(patch.FilePath, ct);
        var block = $"source:\n  file: {fileName}\n  sha256: {sha}\n  strip: {patch.Source?.Strip ?? 1}\n";
        var updated = Regex.Replace(yaml, @"(?m)^source:[ \t]*\r?\n(?:[ \t]+.*(?:\r?\n|$))+", block);
        if (updated == yaml && !yaml.Contains(block)) throw new BottleException($"Couldn't find the 'source:' block in {System.IO.Path.GetFileName(patch.FilePath)} to update.");
        await File.WriteAllTextAsync(patch.FilePath, updated, ct);
        return target;
    }

    /// <summary>
    /// A patch whose text lives in its YAML (source: diff: |) stays that way: the diff is written back into the YAML and
    /// the hash is taken over the text as the YAML gives it back, the same way <see cref="FetchPatchAsync"/> checks it.
    /// </summary>
    private static async Task<string> ExportInlineAsync(PatchDefinition patch, string diff, CancellationToken ct)
    {
        var strip = patch.Source?.Strip ?? 1;
        string Block(string sha) =>
            $"source:\n  sha256: {sha}\n  strip: {strip}\n  diff: |\n" +
            string.Concat(diff.TrimEnd('\n').Split('\n').Select(l => "    " + l + "\n"));

        var yaml = await File.ReadAllTextAsync(patch.FilePath, ct);
        var pattern = new Regex(@"(?m)^source:[ \t]*\r?\n(?:(?:[ \t]+.*|[ \t]*)(?:\r?\n|$))+?(?=^\S|\z)");
        if (!pattern.IsMatch(yaml)) throw new BottleException($"Couldn't find the 'source:' block in {System.IO.Path.GetFileName(patch.FilePath)} to update.");

        // Write once, read the text back the way the resolver does, and pin exactly that.
        await File.WriteAllTextAsync(patch.FilePath, pattern.Replace(yaml, Block(new string('0', 64)), 1), ct);
        var readBack = PatchDefinition.Load(patch.FilePath).Source!.Diff!;
        if (readBack != diff.TrimEnd('\n') + "\n")
        {
            await File.WriteAllTextAsync(patch.FilePath, yaml, ct);
            throw new BottleException($"The diff of '{patch.Id}' has lines YAML can't keep as they are. Use a patch file instead (source: file:).");
        }
        var sha = Hashing.Sha256Text(readBack);
        await File.WriteAllTextAsync(patch.FilePath, pattern.Replace(yaml, Block(sha), 1), ct);
        return patch.FilePath;
    }
}

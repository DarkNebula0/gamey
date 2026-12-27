using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Engines;

/// <summary>Patch tooling against a tiny synthetic "Wine source" tarball. No network involved.</summary>
public class PatchToolsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-patch").FullName;
    private string Home => Path.Combine(_dir, "home");
    private string Patches => Path.Combine(_dir, "recipes", "patches");
    private readonly string _archive;
    private readonly EngineDefinition _engine;

    public PatchToolsTests()
    {
        Directory.CreateDirectory(Patches);
        var src = Path.Combine(_dir, "tarsrc", "sources", "wine");
        Directory.CreateDirectory(Path.Combine(src, "dlls"));
        File.WriteAllText(Path.Combine(src, "a.c"), "int a = 1;\n");
        File.WriteAllText(Path.Combine(src, "b.c"), "int b = 1;\n");
        File.WriteAllText(Path.Combine(src, "dlls", "mouse.c"), "void mouse(void) {}\n");
        File.WriteAllText(Path.Combine(_dir, "tarsrc", "sources", "unrelated.txt"), "not wine\n");
        _archive = Path.Combine(_dir, "base.tar.gz");
        var tar = Proc.Run("/usr/bin/tar", ["-czf", _archive, "-C", Path.Combine(_dir, "tarsrc"), "sources"]);
        Assert.True(tar.Ok, tar.Stderr);

        _engine = new EngineDefinition
        {
            Name = "t", Id = "eng",
            Base = new EngineBase { Id = "base-1", Url = new Uri(_archive).AbsoluteUri, Sha256 = Hashing.Sha256File(_archive), Subtree = "sources/wine" },
        };
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private const string ChangeA = "--- a/a.c\n+++ b/a.c\n@@ -1 +1 @@\n-int a = 1;\n+int a = 2;\n";
    private const string ChangeB = "--- a/b.c\n+++ b/b.c\n@@ -1 +1 @@\n-int b = 1;\n+int b = 2;\n";
    private const string ChangeAAgain = "--- a/a.c\n+++ b/a.c\n@@ -1 +1 @@\n-int a = 1;\n+int a = 99;\n";   // conflicts with ChangeA

    private PatchDefinition AddPatch(string id, string diff, string[]? after = null, bool asUrl = false)
    {
        var patchFile = Path.Combine(Patches, id + ".patch");
        File.WriteAllText(patchFile, diff);
        var sha = Hashing.Sha256File(patchFile);
        var source = asUrl ? $"  url: {new Uri(patchFile).AbsoluteUri}" : $"  file: {id}.patch";
        File.WriteAllText(Path.Combine(Patches, id + ".yml"),
            $"name: {id}\nkind: patch\nbase: base-1\nlicense: LGPL-2.1-or-later\nsource:\n{source}\n  sha256: {sha}\n  strip: 1\n" +
            (after is { Length: > 0 } ? "after:\n" + string.Concat(after.Select(a => $"  - {a}\n")) : ""));
        return PatchDefinition.Load(Path.Combine(Patches, id + ".yml"));
    }

    private List<ResolvedPatch> Series(params string[] ids)
    {
        var (ordered, problems) = PatchSeries.Order(ids.Select(i => new PatchRequest(i, "feature 'test'")), Patches);
        Assert.Empty(problems);
        return ordered;
    }

    [Fact]
    public async Task Extract_takes_only_the_subtree()
    {
        var dest = Path.Combine(_dir, "out");
        await PatchTools.ExtractBaseAsync(_archive, "sources/wine", dest);
        Assert.True(File.Exists(Path.Combine(dest, "a.c")));
        Assert.True(File.Exists(Path.Combine(dest, "dlls", "mouse.c")));
        Assert.False(File.Exists(Path.Combine(dest, "unrelated.txt")));
        await Assert.ThrowsAsync<BottleException>(() => PatchTools.ExtractBaseAsync(_archive, "sources/nope", Path.Combine(_dir, "out2")));
    }

    [Fact]
    public async Task Extracted_source_is_newer_than_objects_an_earlier_build_left_behind()
    {
        // The archive's own times are old; an object from an earlier (differently patched) build is newer than them.
        var srcFile = Path.Combine(_dir, "tarsrc", "sources", "wine", "a.c");
        File.SetLastWriteTimeUtc(srcFile, new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "tarsrc", "sources", "wine", "b.c"), new DateTime(2026, 7, 16, 0, 0, 0, DateTimeKind.Utc));
        var archive = Path.Combine(_dir, "old.tar.gz");
        Assert.True(Proc.Run("/usr/bin/tar", ["-czf", archive, "-C", Path.Combine(_dir, "tarsrc"), "sources"]).Ok);
        var staleObject = DateTime.UtcNow.AddHours(-1);

        var dest = Path.Combine(_dir, "fresh");
        await PatchTools.ExtractBaseAsync(archive, "sources/wine", dest);

        var a = File.GetLastWriteTimeUtc(Path.Combine(dest, "a.c"));
        Assert.True(a > staleObject, $"a.c kept the archive's time {a:o}, so make would keep a stale object");
        // One time for all, so no source file looks newer than another (configure stays as it is).
        Assert.Equal(a, File.GetLastWriteTimeUtc(Path.Combine(dest, "b.c")));
        Assert.Equal(a, File.GetLastWriteTimeUtc(Path.Combine(dest, "dlls", "mouse.c")));
    }

    [Fact]
    public async Task A_clean_series_applies()
    {
        AddPatch("p1", ChangeA); AddPatch("p2", ChangeB, ["p1"]);
        var r = await new PatchTools(Home).CheckAsync(_engine, Series("p2"), _archive);
        Assert.Equal(new[] { "p1", "p2" }, r.Select(x => x.Patch));
        Assert.All(r, x => Assert.Equal(PatchStatus.Ok, x.Status));
        Assert.Empty(Directory.Exists(Path.Combine(Home, "work")) ? Directory.GetDirectories(Path.Combine(Home, "work")) : []);   // temp tree removed
    }

    [Fact]
    public async Task A_conflicting_patch_is_named_and_the_rest_are_skipped()
    {
        AddPatch("p1", ChangeA); AddPatch("clash", ChangeAAgain, ["p1"]); AddPatch("p3", ChangeB, ["clash"]);
        var r = await new PatchTools(Home).CheckAsync(_engine, Series("p3"), _archive);
        Assert.Equal(PatchStatus.Ok, r[0].Status);
        Assert.Equal("clash", r[1].Patch);
        Assert.Equal(PatchStatus.Failed, r[1].Status);
        Assert.Equal("patch 'p3'", r[1].RequestedBy);                  // it is in the series because p3 comes after it
        Assert.Contains("a.c", r[1].Error);
        Assert.Equal(PatchStatus.Skipped, r[2].Status);
    }

    [Fact]
    public async Task A_patch_file_that_changed_since_pinning_is_refused()
    {
        var def = AddPatch("p1", ChangeA);
        File.AppendAllText(Path.Combine(Patches, "p1.patch"), "\n");
        var r = await new PatchTools(Home).CheckAsync(_engine, Series("p1"), _archive);
        Assert.Equal(PatchStatus.Failed, Assert.Single(r).Status);
        Assert.Contains("has changed since it was pinned", r[0].Error);
    }

    [Fact]
    public async Task Fetch_base_checks_the_hash()
    {
        var tools = new PatchTools(Home);
        var (path, sha) = await tools.FetchBaseAsync(_engine);
        Assert.Equal(_engine.Base!.Sha256, sha);
        Assert.StartsWith(Path.Combine(Home, "downloads"), path);

        var wrong = new EngineDefinition { Base = new EngineBase { Url = _engine.Base.Url, Sha256 = new string('0', 64), Subtree = "sources/wine" } };
        var tools2 = new PatchTools(Path.Combine(_dir, "home2"));
        var ex = await Assert.ThrowsAsync<DownloadException>(() => tools2.FetchBaseAsync(wrong));
        Assert.Contains("isn't the one this recipe expects", ex.Message);

        var unpinned = new EngineDefinition { Base = new EngineBase { Url = _engine.Base.Url, Subtree = "sources/wine" } };
        Assert.Equal(_engine.Base.Sha256, (await new PatchTools(Path.Combine(_dir, "home3")).FetchBaseAsync(unpinned)).Sha256);   // reports the real hash so it can be pinned
    }

    [Fact]
    public async Task Fetch_patch_from_a_url_is_hash_checked_and_cached()
    {
        var def = AddPatch("p1", ChangeA, asUrl: true);
        var path = await new PatchTools(Home).FetchPatchAsync(def);
        Assert.Equal(ChangeA, File.ReadAllText(path));
        Assert.StartsWith(Path.Combine(Home, "downloads", "patches"), path);

        File.WriteAllText(Path.Combine(Patches, "p1.patch"), ChangeB);   // the URL now serves something else
        var ex = await Assert.ThrowsAsync<DownloadException>(() => new PatchTools(Path.Combine(_dir, "home9")).FetchPatchAsync(def));
        Assert.Contains("isn't the one this recipe expects", ex.Message);
    }

    [Fact]
    public async Task Workspace_has_one_commit_per_patch()
    {
        AddPatch("p1", ChangeA); AddPatch("p2", ChangeB, ["p1"]);
        var ws = Path.Combine(_dir, "ws");
        await new PatchTools(Home).CreateWorkspaceAsync(_engine, Series("p2"), _archive, ws);

        var log = Proc.Run("/usr/bin/git", ["log", "--format=%s"], ws).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "[patch: p2]", "[patch: p1]", "base: base-1" }, log);
        Assert.Equal("int a = 2;\n", File.ReadAllText(Path.Combine(ws, "a.c")));
        Assert.Equal("int b = 2;\n", File.ReadAllText(Path.Combine(ws, "b.c")));

        await Assert.ThrowsAsync<BottleException>(() => new PatchTools(Home).CreateWorkspaceAsync(_engine, Series("p2"), _archive, ws));   // not empty
    }

    [Fact]
    public async Task Export_round_trips_an_edited_patch()
    {
        AddPatch("p1", ChangeA); var p2 = AddPatch("p2", ChangeB, ["p1"], asUrl: true);
        var tools = new PatchTools(Home);
        var ws = Path.Combine(_dir, "ws");
        await tools.CreateWorkspaceAsync(_engine, Series("p2"), _archive, ws);

        // Edit the way a developer would: change a file and amend the patch's commit.
        File.WriteAllText(Path.Combine(ws, "b.c"), "int b = 3;\n");
        File.WriteAllText(Path.Combine(ws, "new.c"), "int fresh;\n");
        Assert.True(Proc.Run("/usr/bin/git", ["add", "-A"], ws).Ok);
        Assert.True(Proc.Run("/usr/bin/git", ["-c", "user.name=T", "-c", "user.email=t@t", "commit", "-q", "--amend", "--no-edit"], ws).Ok);

        var written = await tools.ExportAsync(ws, p2);

        Assert.Equal(Path.Combine(Patches, "p2.patch"), written);
        Assert.Contains("+int b = 3;", File.ReadAllText(written));
        Assert.Contains("new.c", File.ReadAllText(written));
        var yaml = File.ReadAllText(Path.Combine(Patches, "p2.yml"));
        Assert.Contains("file: p2.patch", yaml);                       // URL patch became a local file patch
        Assert.DoesNotContain("url:", yaml);
        Assert.Contains($"sha256: {Hashing.Sha256File(written)}", yaml);

        // The whole series still applies, and with the new content.
        var reloaded = Series("p2");
        var results = await tools.CheckAsync(_engine, reloaded, _archive);
        Assert.All(results, r => Assert.Equal(PatchStatus.Ok, r.Status));
    }

    [Fact]
    public async Task Export_keeps_an_inline_patch_inline()
    {
        AddPatch("p1", ChangeA);
        var yamlFile = Path.Combine(Patches, "p2.yml");
        File.WriteAllText(yamlFile,
            "name: p2\nkind: patch\nbase: base-1\nlicense: LGPL-2.1-or-later\nsource:\n" +
            $"  sha256: {Hashing.Sha256Text(ChangeB)}\n  strip: 1\n  diff: |\n" +
            string.Concat(ChangeB.TrimEnd('\n').Split('\n').Select(l => "    " + l + "\n")) +
            "after:\n  - p1\n");
        var p2 = PatchDefinition.Load(yamlFile);
        Assert.Equal(ChangeB.TrimEnd('\n') + "\n", p2.Source!.Diff);   // the fixture itself round-trips

        var tools = new PatchTools(Home);
        var ws = Path.Combine(_dir, "ws");
        await tools.CreateWorkspaceAsync(_engine, Series("p2"), _archive, ws);
        File.WriteAllText(Path.Combine(ws, "b.c"), "int b = 3;\n");
        File.WriteAllText(Path.Combine(ws, "new.c"), "\tint fresh;\n\nint after_blank;\n");
        Assert.True(Proc.Run("/usr/bin/git", ["add", "-A"], ws).Ok);
        Assert.True(Proc.Run("/usr/bin/git", ["-c", "user.name=T", "-c", "user.email=t@t", "commit", "-q", "--amend", "--no-edit"], ws).Ok);

        var written = await tools.ExportAsync(ws, p2);

        Assert.Equal(yamlFile, written);
        Assert.False(File.Exists(Path.Combine(Patches, "p2.patch")));      // no file next to the recipe
        var reloaded = PatchDefinition.Load(yamlFile);
        Assert.Null(reloaded.Source!.File);
        Assert.Contains("+int b = 3;", reloaded.Source.Diff);
        Assert.Contains("+\tint fresh;", reloaded.Source.Diff);
        Assert.Equal(Hashing.Sha256Text(reloaded.Source.Diff!), reloaded.Source.Sha256);
        Assert.Contains("after:\n  - p1", File.ReadAllText(yamlFile));     // the rest of the YAML is kept

        var results = await tools.CheckAsync(_engine, Series("p2"), _archive);
        Assert.All(results, r => Assert.Equal(PatchStatus.Ok, r.Status));
    }

    [Fact]
    public async Task Edit_and_save_turn_changes_into_the_patch_and_keep_the_workspace()
    {
        AddPatch("p1", ChangeA); var p2 = AddPatch("p2", ChangeB, ["p1"]);
        var tools = new PatchTools(Home);
        var ws = await tools.EditWorkspaceAsync(_engine, Series("p2"));
        Assert.False(ws.Reused);
        Assert.Equal(["b.c"], ws.Files);                                       // only what this patch changes
        Assert.Equal("int a = 2;\n", File.ReadAllText(Path.Combine(ws.Dir, "a.c")));   // the patch it comes after is in

        var before = File.ReadAllText(Path.Combine(Patches, "p2.patch"));
        Assert.Null(await tools.SaveEditAsync(ws.Dir, p2));                    // nothing edited: byte for byte the same patch
        Assert.Equal(before, File.ReadAllText(Path.Combine(Patches, "p2.patch")));

        File.WriteAllText(Path.Combine(ws.Dir, "b.c"), "int b = 7;\n");
        var saved = (await tools.SaveEditAsync(ws.Dir, p2))!.Value;
        Assert.Equal(Path.Combine(Patches, "p2.patch"), saved.File);
        Assert.Contains("+int b = 7;", File.ReadAllText(saved.File));
        Assert.Equal(saved.Sha256, PatchDefinition.Load(p2.FilePath).Source!.Sha256);

        Assert.True((await tools.EditWorkspaceAsync(_engine, Series("p2"))).Reused);     // it matches the saved patch
        AddPatch("p1", ChangeA.Replace("= 2", "= 5"));
        ws = await tools.EditWorkspaceAsync(_engine, Series("p2"));
        Assert.False(ws.Reused);                                               // the patch before it changed: made again
        Assert.Equal("int a = 5;\n", File.ReadAllText(Path.Combine(ws.Dir, "a.c")));
        await Assert.ThrowsAsync<BottleException>(() => tools.SaveEditAsync(ws.Dir, PatchDefinition.Load(Path.Combine(Patches, "p1.yml"))));   // another patch's workspace
    }

    [Fact]
    public async Task Export_without_a_matching_commit_explains_itself()
    {
        var p1 = AddPatch("p1", ChangeA);
        var ws = Path.Combine(_dir, "ws");
        await new PatchTools(Home).CreateWorkspaceAsync(_engine, [], _archive, ws);
        var ex = await Assert.ThrowsAsync<BottleException>(() => new PatchTools(Home).ExportAsync(ws, p1));
        Assert.Contains("no commit '[patch: p1]'", ex.Message);
    }
}

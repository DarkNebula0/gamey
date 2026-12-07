using Gamey.Core.Warmup;
using Xunit;

namespace Gamey.Core.Tests.Warmup;

public class AssetStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamey-assets-" + Guid.NewGuid().ToString("N"));
    public AssetStoreTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* cleaned later */ } }

    private static readonly (string, uint, byte)[] Mesh = [("POSITION", 0, 7), ("TEXCOORD", 0, 3)];

    /// <summary>A folder shaped like the extractor's output: one program of a shader called Lit.</summary>
    private string Fixture(string name, byte salt)
    {
        var dir = Path.Combine(_root, name, "Lit.shader.bytecode");
        Directory.CreateDirectory(dir);
        var n = 0;
        foreach (var code in new[] { TestDxbc.Vertex(Mesh), TestDxbc.Pixel(salt) })
        {
            var f = Path.Combine(dir, $"{n++:0000}_endfield_dxbc_{n}.dxbc");
            File.WriteAllBytes(f, code);
            File.WriteAllText(f + ".metadata.json", "{\"SourceSubShaderIndex\":0,\"SourcePassIndex\":0,\"SourcePassName\":\"ForwardLit\",\"SourceProgramBlobIndex\":1,\"SourceSubProgramIndex\":0,\"SourceCompiledKeywords\":[],\"SourceLocalKeywords\":[]}");
        }
        File.WriteAllText(Path.Combine(_root, name, "Lit.shader"), "// shader text");
        return Path.Combine(_root, name);
    }

    /// <summary>A stand-in for the real extractor: an executable that copies a prepared folder to the output folder it is given.</summary>
    private string FakeExtractor(string fixture, int exitCode = 0)
    {
        var dir = Path.Combine(_root, "extractor");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "AnimeStudio.CLI");
        File.WriteAllText(exe, $"#!/bin/sh\necho \"$ANIMESTUDIO_EXPORT_SHADER_BYTECODE_SIDECARS $*\" > \"{_root}/extractor-args.txt\"\ncp -R \"{fixture}/.\" \"$2\"\nexit {exitCode}\n");
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(dir, "libhostfxr.dylib"), "");     // what marks a self-contained build: it starts directly
        return dir;
    }

    private static string Data(string root, params (string Block, int Bytes)[] blocks)
    {
        var data = Path.Combine(root, "VFS");
        foreach (var (b, size) in blocks)
        {
            Directory.CreateDirectory(Path.Combine(data, b));
            File.WriteAllText(Path.Combine(data, b, b + ".blc"), "index of " + b);
            File.WriteAllBytes(Path.Combine(data, b, "x.chk"), new byte[size]);
        }
        return data;
    }

    [Fact]
    public void A_catalog_survives_being_saved_and_loaded_with_its_bytecode()
    {
        var scratch = Fixture("a", 1);
        var c = new AssetCatalog(); c.Scan(scratch);
        var store = Path.Combine(_root, "store");
        c.Save(Path.Combine(store, "B1"));
        Directory.Delete(scratch, true);                                     // the extractor's output is gone

        var loaded = AssetCatalog.Load(store);
        var pair = Assert.Single(loaded.Pairs);
        Assert.Equal("ForwardLit", pair.Pass);
        Assert.Equal("Lit", pair.Shader);
        Assert.Equal("POSITION 0:3|TEXCOORD 0:2", loaded.SignatureOf(pair.Vs));
        Assert.True(File.Exists(loaded.PathOf(pair.Vs)));
        Assert.True(File.Exists(loaded.PathOf(pair.Ps)));
        Assert.Equal(pair.Ps, Dxbc.HashText(File.ReadAllBytes(loaded.PathOf(pair.Ps)!)));
    }

    [Fact]
    public async Task Ingest_runs_the_extractor_stores_the_block_and_cleans_up()
    {
        var extractor = ShaderExtractor.Locate(k => k == ShaderExtractor.FolderEnv ? FakeExtractor(Fixture("fx", 1)) : null)!;
        var data = Data(_root, ("0CE8FA57", 10));
        var store = new AssetStore(Path.Combine(_root, "assets"), Path.Combine(_root, "scratch"));
        var stamp = AssetStore.StampOf(Path.Combine(data, "0CE8FA57"), extractor.Version);

        Assert.False(store.IsCurrent("0CE8FA57", stamp));
        Assert.Equal(1, await store.IngestAsync(extractor, data, "0CE8FA57", "ArknightsEndfield", stamp, default));
        Assert.True(store.IsCurrent("0CE8FA57", stamp));
        Assert.False(Directory.Exists(Path.Combine(_root, "scratch", "0CE8FA57")));
        Assert.Single(AssetCatalog.Load(Path.Combine(_root, "assets")).Pairs);
        var args = File.ReadAllText(Path.Combine(_root, "extractor-args.txt"));
        Assert.StartsWith("1 ", args);                                       // the bytecode sidecars are switched on
        Assert.Contains("--game ArknightsEndfield --types Shader", args);
        Assert.Contains("--map_op None", args);
    }

    [Fact]
    public void The_stamp_changes_with_the_blocks_index_or_the_extractor_build_and_nothing_else()
    {
        var data = Data(_root, ("B1", 1));
        var block = Path.Combine(data, "B1");
        var a = AssetStore.StampOf(block, "v1");
        File.WriteAllBytes(Path.Combine(block, "x.chk"), new byte[5000]);    // a data file: the index decides, not the size
        Assert.Equal(a, AssetStore.StampOf(block, "v1"));
        Assert.NotEqual(a, AssetStore.StampOf(block, "v2"));
        File.WriteAllText(Path.Combine(block, "B1.blc"), "a new index");
        Assert.NotEqual(a, AssetStore.StampOf(block, "v1"));
    }

    [Fact]
    public void A_named_block_can_be_a_single_file_and_its_stamp_follows_the_file()
    {
        // HoYoverse games (Petit Planet) keep every .blk in one folder: the recipe names the files that hold shaders.
        var data = Path.Combine(_root, "blocks00");
        Directory.CreateDirectory(data);
        var file = Path.Combine(data, "12345678.blk");
        File.WriteAllBytes(file, new byte[100]);
        Assert.Equal(["12345678.blk"], AssetStore.BlocksToRead(data, ["12345678.blk", "99999999.blk"]));

        var a = AssetStore.StampOf(file, "v1");
        Assert.Equal(a, AssetStore.StampOf(file, "v1"));
        Assert.NotEqual(a, AssetStore.StampOf(file, "v2"));
        File.WriteAllBytes(file, new byte[200]);                              // a game update rewrites the block
        Assert.NotEqual(a, AssetStore.StampOf(file, "v1"));
    }

    [Fact]
    public void Without_a_list_only_small_blocks_are_read_and_a_list_wins()
    {
        var data = Data(_root, ("SMALL", 100), ("BIG", 5000), ("OTHER", 50));
        Assert.Equal(["OTHER", "SMALL"], AssetStore.BlocksToRead(data, [], maxBytes: 1000));
        Assert.Equal(["BIG"], AssetStore.BlocksToRead(data, ["BIG", "GONE"]));
        Assert.Empty(AssetStore.BlocksToRead(Path.Combine(_root, "nothing"), []));
    }

    [Fact]
    public async Task A_failing_extractor_is_reported_and_leaves_no_half_stored_block()
    {
        var extractor = ShaderExtractor.Locate(k => k == ShaderExtractor.FolderEnv ? FakeExtractor(Fixture("fx", 1), exitCode: 3) : null)!;
        var data = Data(_root, ("B1", 10));
        var store = new AssetStore(Path.Combine(_root, "assets"), Path.Combine(_root, "scratch"));
        var ex = await Assert.ThrowsAsync<Gamey.Core.Bottles.BottleException>(() => store.IngestAsync(extractor, data, "B1", "G", "s", default));
        Assert.Contains("exit code 3", ex.Message);
        Assert.False(store.IsCurrent("B1", "s"));
        Assert.False(Directory.Exists(Path.Combine(_root, "scratch", "B1")));
    }

    [Fact]
    public void An_extractor_is_found_where_the_environment_points_and_not_otherwise()
    {
        Assert.Null(ShaderExtractor.Locate(k => k == ShaderExtractor.FolderEnv ? Path.Combine(_root, "nope") : null));
        Assert.NotNull(ShaderExtractor.Locate(k => k == ShaderExtractor.FolderEnv ? FakeExtractor(Fixture("fx", 1)) : null));
    }
}

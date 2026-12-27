using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Gamey.Core.Language;

namespace Gamey.Core.Tests.Language;

/// <summary>The language server over its two streams, the way the editor talks to it.</summary>
public sealed class LspServerTests : IDisposable
{
    private readonly Pipe _toServer = new(), _fromServer = new();
    private readonly Stream _in, _out;
    private readonly Task<int> _run;
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-lsp-test").FullName;
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(20));

    public LspServerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "recipes", "features"));
        _in = _toServer.Writer.AsStream();
        _out = _fromServer.Reader.AsStream();
        _run = new LspServer(_toServer.Reader.AsStream(), _fromServer.Writer.AsStream(), () => null, Path.Combine(_root, "work")) { ResolverDelay = TimeSpan.FromMilliseconds(10) }.RunAsync();
    }

    public void Dispose()
    {
        _in.Dispose();
        _timeout.Dispose();
        Directory.Delete(_root, true);
    }

    private async Task Send(string body) => await _in.WriteAsync(Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}"), _timeout.Token);

    private Task Send(int? id, string method, JsonObject? p = null)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (id is not null) o["id"] = id;
        if (p is not null) o["params"] = p;
        return Send(o.ToJsonString());
    }

    private async Task<JsonNode> Read()
    {
        var header = new StringBuilder();
        var one = new byte[1];
        while (!header.ToString().EndsWith("\r\n\r\n")) { await _out.ReadExactlyAsync(one, _timeout.Token); header.Append((char)one[0]); }
        var body = new byte[int.Parse(header.ToString().Split("Content-Length:")[1].Split('\r')[0])];
        await _out.ReadExactlyAsync(body, _timeout.Token);
        return JsonNode.Parse(body)!;
    }

    private async Task<JsonNode> Until(Func<JsonNode, bool> wanted) { while (true) { var m = await Read(); if (wanted(m)) return m; } }

    [Fact]
    public async Task Opening_and_fixing_a_recipe_from_initialize_to_exit()
    {
        await Send(1, "initialize", new JsonObject { ["initializationOptions"] = new JsonObject { ["checkCode"] = false } });
        var init = await Until(m => (int?)m["id"] == 1);
        Assert.True((bool)init["result"]!["capabilities"]!["hoverProvider"]!);

        var uri = new Uri(Path.Combine(_root, "recipes", "gäme.yml")).AbsoluteUri;   // more bytes than letters
        await Send(null, "textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 1, ["text"] = "name: Gäme\nuses:\n  - feature: nope\n" } });
        var bad = await Until(m => (string?)m["method"] == "textDocument/publishDiagnostics");
        Assert.Contains("nope", bad["params"]!["diagnostics"]!.ToJsonString());

        await Send(null, "textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 2 }, ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = "name: Gäme\n" }),
        });
        await Until(m => (string?)m["method"] == "textDocument/publishDiagnostics" && m["params"]!["diagnostics"]!.AsArray().Count == 0);

        await Send(2, "shutdown");
        await Until(m => (int?)m["id"] == 2);
        await Send(null, "exit");
        Assert.Equal(0, await _run.WaitAsync(_timeout.Token));
    }

    [Fact]
    public async Task Broken_messages_get_an_error_or_are_skipped_and_the_server_goes_on()
    {
        await Send("{ this is not json");
        await Send(7, "textDocument/didOpen", new JsonObject());   // nothing in it
        var error = await Until(m => (int?)m["id"] == 7);
        Assert.Equal(-32603, (int)error["error"]!["code"]!);
        await Send(8, "initialize");
        Assert.NotNull((await Until(m => (int?)m["id"] == 8))["result"]);
        await Send(null, "exit");
        Assert.Equal(1, await _run.WaitAsync(_timeout.Token));   // exit without shutdown
    }
}

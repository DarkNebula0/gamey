using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Gamey.Core.Recipes;

namespace Gamey.Core.Language;

/// <summary>
/// A small Language Server Protocol server for recipe files (`gamey lsp`), speaking JSON-RPC over two streams. It only
/// handles what the editor extension uses: open/change/save/close, diagnostics (the resolver at once, compiled code
/// blocks a moment later), completion, hover, go-to, references, quick fixes and inlay hints.
/// </summary>
public sealed class LspServer
{
    private readonly Stream _in;
    private readonly Stream _out;
    private readonly Func<string?> _findMingw;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, Doc> _docs = new();
    private readonly ConcurrentDictionary<string, RecipeLanguageService> _services = new();
    private readonly ScriptChecker _scripts;
    private bool _shutdown;
    /// <summary>Compile the code blocks (initializationOptions.checkCode; on unless the editor says otherwise).</summary>
    private bool _checkCode = true;

    private sealed class Doc
    {
        public required string Uri { get; init; }
        public required string Path { get; init; }
        public string Text { get; set; } = "";
        public int Version { get; set; }
        public CancellationTokenSource? Pending { get; set; }
        public IReadOnlyList<EditorDiagnostic> Resolver { get; set; } = [];
        public (int Version, IReadOnlyList<EditorDiagnostic> List) Scripts { get; set; } = (-1, []);
    }

    /// <summary>How long after the last keystroke the resolver runs, and the compilers.</summary>
    public TimeSpan ResolverDelay { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan ScriptDelay { get; init; } = TimeSpan.FromMilliseconds(1200);

    public LspServer(Stream input, Stream output, Func<string?> findMingw, string? scriptWorkDir = null)
    {
        _in = input;
        _out = output;
        _findMingw = findMingw;
        _scripts = new ScriptChecker(scriptWorkDir ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gamey-lsp"), findMingw);
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var body = await ReadMessageAsync(ct).ConfigureAwait(false);
            if (body is null) return _shutdown ? 0 : 1;
            JsonNode? msg;
            try { msg = JsonNode.Parse(body); }
            catch (JsonException) { continue; }
            if (msg is not JsonObject o) continue;
            var method = o["method"]?.GetValue<string>();
            var id = o["id"];
            if (method == "exit") return _shutdown ? 0 : 1;
            try
            {
                var result = Handle(method, o["params"] as JsonObject);
                if (id is not null) await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (id is not null)
                    await SendAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(),
                        ["error"] = new JsonObject { ["code"] = -32603, ["message"] = ex.Message },
                    }).ConfigureAwait(false);
                else await LogAsync($"{method}: {ex.Message}").ConfigureAwait(false);
            }
        }
        return 0;
    }

    // ------------------------------------------------------------------ dispatch

    private JsonNode? Handle(string? method, JsonObject? p)
    {
        switch (method)
        {
            case "initialize":
                if (p?["initializationOptions"]?["checkCode"] is JsonValue cc && cc.TryGetValue<bool>(out var check)) _checkCode = check;
                return new JsonObject
                {
                    ["capabilities"] = new JsonObject
                    {
                        ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 1, ["save"] = new JsonObject { ["includeText"] = false } },
                        ["completionProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray(":", " ", "{", "-") },
                        ["hoverProvider"] = true,
                        ["definitionProvider"] = true,
                        ["referencesProvider"] = true,
                        ["codeActionProvider"] = new JsonObject { ["codeActionKinds"] = new JsonArray("quickfix") },
                        ["inlayHintProvider"] = true,
                        ["documentLinkProvider"] = new JsonObject { ["resolveProvider"] = false },
                        ["codeLensProvider"] = new JsonObject { ["resolveProvider"] = false },
                        ["semanticTokensProvider"] = new JsonObject
                        {
                            ["legend"] = new JsonObject
                            {
                                ["tokenTypes"] = new JsonArray(TokenTypes.Select(t => (JsonNode?)t).ToArray()),
                                ["tokenModifiers"] = new JsonArray("missing"),
                            },
                            ["full"] = true,
                        },
                    },
                    ["serverInfo"] = new JsonObject { ["name"] = "gamey", ["version"] = $"protocol {KeyHints.CurrentProtocol}" },
                };
            case "initialized": return null;
            case "shutdown": _shutdown = true; return null;
            case "textDocument/didOpen":
            {
                var td = p!["textDocument"]!;
                var doc = new Doc { Uri = td["uri"]!.GetValue<string>(), Path = PathOf(td["uri"]!.GetValue<string>()) };
                doc.Text = td["text"]!.GetValue<string>();
                doc.Version = td["version"]?.GetValue<int>() ?? 0;
                _docs[doc.Uri] = doc;
                Schedule(doc, TimeSpan.Zero, scripts: true);
                return null;
            }
            case "textDocument/didChange":
            {
                if (!_docs.TryGetValue(p!["textDocument"]!["uri"]!.GetValue<string>(), out var doc)) return null;
                var changes = p["contentChanges"]!.AsArray();
                if (changes.Count > 0) doc.Text = changes[^1]!["text"]!.GetValue<string>();   // full sync
                doc.Version = p["textDocument"]!["version"]?.GetValue<int>() ?? doc.Version + 1;
                Schedule(doc, ResolverDelay, scripts: true);
                return null;
            }
            case "textDocument/didSave":
            {
                if (_docs.TryGetValue(p!["textDocument"]!["uri"]!.GetValue<string>(), out var doc))
                {
                    if (ServiceFor(doc.Path) is { } s) s.Workspace.Update(doc.Path, null);
                    Schedule(doc, TimeSpan.Zero, scripts: true);
                }
                return null;
            }
            case "textDocument/didClose":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                if (_docs.TryRemove(uri, out var doc))
                {
                    doc.Pending?.Cancel();
                    if (ServiceFor(doc.Path) is { } s) s.Workspace.Update(doc.Path, null);
                    _ = PublishAsync(uri, -1, []);
                }
                return null;
            }
            case "workspace/didChangeWatchedFiles":
            {
                foreach (var ch in p!["changes"]!.AsArray())
                {
                    var path = PathOf(ch!["uri"]!.GetValue<string>());
                    if (ServiceFor(path) is { } s && !_docs.Values.Any(d => d.Path == path)) s.Workspace.Update(path, null);
                }
                return null;
            }
            case "textDocument/completion":
            {
                var (doc, svc, line, col) = At(p!);
                if (doc is null || svc is null) return new JsonArray();
                var items = new JsonArray();
                foreach (var c in svc.Complete(doc.Path, doc.Text, line, col))
                {
                    var item = new JsonObject
                    {
                        ["label"] = c.Label,
                        ["kind"] = LspKind(c.Kind),
                        ["textEdit"] = new JsonObject { ["range"] = Range(line, c.ReplaceStart, line, c.ReplaceEnd), ["newText"] = c.Insert },
                        ["insertTextFormat"] = c.IsSnippet ? 2 : 1,
                    };
                    if (c.Detail is not null) item["detail"] = c.Detail;
                    if (c.Documentation is not null) item["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = c.Documentation };
                    if (c.SortText is not null) item["sortText"] = c.SortText;
                    if (c.ReplaceStart == 0 && c.Kind == ItemKind.Snippet) item["filterText"] = doc.Text.Split('\n')[line][..col];
                    items.Add(item);
                }
                return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
            }
            case "textDocument/hover":
            {
                var (doc, svc, line, col) = At(p!);
                if (doc is null || svc?.Hover(doc.Path, doc.Text, line, col) is not { } md) return null;
                return new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = md } };
            }
            case "textDocument/definition":
            {
                var (doc, svc, line, col) = At(p!);
                if (doc is null || svc?.Definition(doc.Text, line, col, doc.Path) is not { } loc) return null;
                return Location(loc);
            }
            case "textDocument/references":
            {
                var (doc, svc, line, col) = At(p!);
                var arr = new JsonArray();
                if (doc is null || svc is null) return arr;
                foreach (var loc in svc.References(doc.Path, doc.Text, line, col)) arr.Add(Location(loc));
                return arr;
            }
            case "textDocument/codeAction":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                var arr = new JsonArray();
                foreach (var d in p["context"]?["diagnostics"]?.AsArray() ?? [])
                {
                    if (d?["data"] is not JsonObject fix) continue;
                    var edit = new JsonObject
                    {
                        ["range"] = Range(fix["line"]!.GetValue<int>(), fix["start"]!.GetValue<int>(), fix["line"]!.GetValue<int>(), fix["end"]!.GetValue<int>()),
                        ["newText"] = fix["newText"]!.GetValue<string>(),
                    };
                    arr.Add(new JsonObject
                    {
                        ["title"] = fix["title"]!.GetValue<string>(),
                        ["kind"] = "quickfix",
                        ["isPreferred"] = true,
                        ["diagnostics"] = new JsonArray(d.DeepClone()),
                        ["edit"] = new JsonObject { ["changes"] = new JsonObject { [uri] = new JsonArray(edit) } },
                    });
                }
                return arr;
            }
            case "textDocument/inlayHint":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                var arr = new JsonArray();
                if (!_docs.TryGetValue(uri, out var doc) || ServiceFor(doc.Path) is not { } svc) return arr;
                var from = p["range"]?["start"]?["line"]?.GetValue<int>() ?? 0;
                var to = p["range"]?["end"]?["line"]?.GetValue<int>() ?? int.MaxValue;
                foreach (var h in svc.LineHints(doc.Text, doc.Path).Where(h => h.Line >= from && h.Line <= to))
                {
                    var hint = new JsonObject
                    {
                        ["position"] = new JsonObject { ["line"] = h.Line, ["character"] = h.Column },
                        ["label"] = "  " + h.Label,
                        ["paddingLeft"] = true,
                    };
                    if (h.Tooltip is not null) hint["tooltip"] = new JsonObject { ["kind"] = "markdown", ["value"] = h.Tooltip };
                    arr.Add(hint);
                }
                return arr;
            }
            case "textDocument/semanticTokens/full":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                var data = new JsonArray();
                if (_docs.TryGetValue(uri, out var doc) && ServiceFor(doc.Path) is { } svc)
                {
                    int prevLine = 0, prevStart = 0;
                    foreach (var l in svc.Links(doc.Text).OrderBy(l => l.Line).ThenBy(l => l.Start))
                    {
                        var type = Array.IndexOf(TokenTypes, "gamey" + char.ToUpperInvariant(l.Kind[0]) + l.Kind[1..]);
                        if (type < 0) continue;
                        var dl = l.Line - prevLine;
                        data.Add(dl); data.Add(dl == 0 ? l.Start - prevStart : l.Start); data.Add(l.Length); data.Add(type); data.Add(l.File is null ? 1 : 0);
                        prevLine = l.Line; prevStart = l.Start;
                    }
                }
                return new JsonObject { ["data"] = data };
            }
            case "textDocument/codeLens":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                var arr = new JsonArray();
                if (!_docs.TryGetValue(uri, out var doc) || ServiceFor(doc.Path) is not { } svc) return arr;
                foreach (var l in svc.BlockLenses(doc.Path, doc.Text))
                    arr.Add(new JsonObject
                    {
                        ["range"] = Range(l.Line, 0, l.Line, 0),
                        ["command"] = new JsonObject
                        {
                            ["title"] = l.Title,
                            ["command"] = l.Command,
                            ["arguments"] = new JsonArray(new JsonObject
                            {
                                ["uri"] = uri, ["key"] = l.Key, ["occurrence"] = l.Occurrence, ["languageId"] = l.LanguageId,
                                ["extension"] = l.Extension, ["name"] = l.Name, ["arch"] = l.Arch, ["kind"] = l.Kind,
                            }),
                        },
                    });
                return arr;
            }
            case "gamey/toolchain":
            {
                var mingw = _findMingw();
                return new JsonObject { ["mingw"] = mingw };
            }
            case "textDocument/documentLink":
            {
                var uri = p!["textDocument"]!["uri"]!.GetValue<string>();
                var arr = new JsonArray();
                if (!_docs.TryGetValue(uri, out var doc) || ServiceFor(doc.Path) is not { } svc) return arr;
                foreach (var l in svc.Links(doc.Text).Where(l => l.File is not null))
                    arr.Add(new JsonObject
                    {
                        ["range"] = Range(l.Line, l.Start, l.Line, l.Start + l.Length),
                        ["target"] = new Uri(l.File!).AbsoluteUri,
                        ["tooltip"] = $"Open {RecipeLanguageService.KindWord(l.Kind)} {l.Name}",
                    });
                return arr;
            }
            default:
                return null;   // notifications and requests we don't offer
        }
    }

    private (Doc?, RecipeLanguageService?, int, int) At(JsonObject p)
    {
        var uri = p["textDocument"]!["uri"]!.GetValue<string>();
        var line = p["position"]!["line"]!.GetValue<int>();
        var col = p["position"]!["character"]!.GetValue<int>();
        if (!_docs.TryGetValue(uri, out var doc)) return (null, null, line, col);
        return (doc, ServiceFor(doc.Path), line, col);
    }

    private RecipeLanguageService? ServiceFor(string path)
    {
        if (RecipeWorkspace.RootFor(path) is not { } root) return null;
        return _services.GetOrAdd(root, r => new RecipeLanguageService(new RecipeWorkspace(r)));
    }

    // ------------------------------------------------------------------ diagnostics

    private void Schedule(Doc doc, TimeSpan delay, bool scripts)
    {
        doc.Pending?.Cancel();
        var cts = new CancellationTokenSource();
        doc.Pending = cts;
        var version = doc.Version;
        var text = doc.Text;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                if (ServiceFor(doc.Path) is not { } svc) return;
                svc.Workspace.Update(doc.Path, text);
                doc.Resolver = svc.Diagnose(doc.Path, text);
                await PublishAsync(doc, version).ConfigureAwait(false);
                if (!scripts || !_checkCode) return;
                var rest = ScriptDelay - delay;
                if (rest > TimeSpan.Zero) await Task.Delay(rest, cts.Token).ConfigureAwait(false);
                var found = await _scripts.CheckAsync(text, cts.Token).ConfigureAwait(false);
                doc.Scripts = (version, found);
                await PublishAsync(doc, version).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { await LogAsync($"checking {doc.Path}: {ex.Message}").ConfigureAwait(false); }
        });
    }

    private Task PublishAsync(Doc doc, int version)
    {
        if (doc.Version != version) return Task.CompletedTask;   // a newer edit will publish
        var list = doc.Resolver.Concat(doc.Scripts.Version == version ? doc.Scripts.List : []).ToList();
        return PublishAsync(doc.Uri, version, list);
    }

    private Task PublishAsync(string uri, int version, IReadOnlyList<EditorDiagnostic> list)
    {
        var arr = new JsonArray();
        foreach (var d in list)
        {
            var message = d.Hint is null ? d.Message : $"{d.Message}\n{d.Hint}";
            var o = new JsonObject
            {
                ["range"] = Range(d.Line, d.Column, d.Line, d.EndColumn < 0 ? 10_000 : d.EndColumn),
                ["severity"] = d.Severity switch { Severity.Error => 1, Severity.Warning => 2, _ => 3 },
                ["source"] = d.Source,
                ["message"] = message,
            };
            if (d.Fix is { } f)
                o["data"] = new JsonObject { ["title"] = f.Title, ["line"] = f.Line, ["start"] = f.StartColumn, ["end"] = f.EndColumn, ["newText"] = f.NewText };
            arr.Add(o);
        }
        var p = new JsonObject { ["uri"] = uri, ["diagnostics"] = arr };
        if (version >= 0) p["version"] = version;
        return SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics", ["params"] = p });
    }

    // ------------------------------------------------------------------ wire

    private async Task<string?> ReadMessageAsync(CancellationToken ct)
    {
        var length = -1;
        while (true)
        {
            var header = await ReadLineAsync(ct).ConfigureAwait(false);
            if (header is null) return null;
            if (header.Length == 0) break;
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header["Content-Length:".Length..].Trim());
        }
        if (length < 0) return "";
        var buf = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await _in.ReadAsync(buf.AsMemory(read, length - read), ct).ConfigureAwait(false);
            if (n == 0) return null;
            read += n;
        }
        return Encoding.UTF8.GetString(buf);
    }

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var n = await _in.ReadAsync(one, ct).ConfigureAwait(false);
            if (n == 0) return sb.Length == 0 ? null : sb.ToString();
            if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)one[0]);
        }
    }

    private async Task SendAsync(JsonObject msg)
    {
        var body = Encoding.UTF8.GetBytes(msg.ToJsonString());
        var head = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await _out.WriteAsync(head).ConfigureAwait(false);
            await _out.WriteAsync(body).ConfigureAwait(false);
            await _out.FlushAsync().ConfigureAwait(false);
        }
        finally { _write.Release(); }
    }

    private Task LogAsync(string message) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "window/logMessage", ["params"] = new JsonObject { ["type"] = 3, ["message"] = message } });

    private static JsonObject Range(int l1, int c1, int l2, int c2) => new()
    {
        ["start"] = new JsonObject { ["line"] = l1, ["character"] = c1 },
        ["end"] = new JsonObject { ["line"] = l2, ["character"] = c2 },
    };

    private static JsonObject Location(FileLocation loc) => new() { ["uri"] = new Uri(loc.File).AbsoluteUri, ["range"] = Range(loc.Line, 0, loc.Line, 0) };

    private static string PathOf(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : uri;

    /// <summary>Semantic token types: one per kind of file a name can point at (the extension gives each its colour).</summary>
    public static readonly string[] TokenTypes = ["gameyFeature", "gameyRecipe", "gameyPatch", "gameyRuntime", "gameyEngine", "gameyTest"];

    private static int LspKind(ItemKind k) => k switch
    {
        ItemKind.Key => 10,          // Property
        ItemKind.Value => 12,        // Value
        ItemKind.Feature => 9,       // Module
        ItemKind.Recipe => 17,       // File
        ItemKind.Runtime => 7,       // Class
        ItemKind.Patch => 18,        // Reference
        ItemKind.Engine => 8,        // Interface
        ItemKind.Test => 22,         // Struct
        ItemKind.Option => 20,       // EnumMember
        ItemKind.Placeholder => 6,   // Variable
        _ => 15,                     // Snippet
    };
}

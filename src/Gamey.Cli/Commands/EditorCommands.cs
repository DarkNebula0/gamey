using Gamey.Core.Language;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;
using Gamey.Core.Testing;
using System.Text.Json.Nodes;

namespace Gamey.Cli.Commands;

/// <summary>What the VS Code extension talks to, besides the --json lists.</summary>
internal static class EditorCommands
{
    /// <summary>`gamey lsp`: the language server for the VS Code extension. Stdout carries the protocol only, so everything else goes to stderr.</summary>
    public static async Task<int> Lsp(CliContext c)
    {
        var stdout = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        string? FindMingw()
        {
            try { return new ProbeTools(StorageLocation.Resolve(c.Settings)).FindMingw(); }
            catch (Exception) { return null; }
        }
        return await new LspServer(Console.OpenStandardInput(), stdout, FindMingw).RunAsync();
    }

    /// <summary>`gamey schema export`: KeyHints as JSON (protocol, kinds, allowed keys by place, renamed keys, value lists, help).</summary>
    public static int SchemaExport()
    {
        var schema = new JsonObject
        {
            ["protocol"] = KeyHints.CurrentProtocol,
            ["kinds"] = new JsonArray(KeyHints.Kinds.Select(k => (JsonNode?)k).ToArray()),
            ["places"] = new JsonObject(KeyHints.Allowed.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
                KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Select(v => (JsonNode?)v).ToArray())))),
            ["renamed"] = new JsonArray(KeyHints.Renamed.Select(kv => (JsonNode?)new JsonObject
                { ["place"] = kv.Key.Place, ["old"] = kv.Key.Old, ["new"] = kv.Value }).ToArray()),
            ["values"] = new JsonObject
            {
                ["wine.sync"] = new JsonArray(KeyHints.SyncModes.Select(v => (JsonNode?)v).ToArray()),
                ["wine.architecture"] = new JsonArray(KeyHints.Architectures.Select(v => (JsonNode?)v).ToArray()),
                ["wine.windows_version"] = new JsonArray(KeyHints.WindowsVersions.Keys.Select(v => (JsonNode?)v).ToArray()),
                ["dll_overrides.*"] = new JsonArray(KeyHints.DllOverrideValues.Select(v => (JsonNode?)v).ToArray()),
            },
            ["help"] = new JsonObject(KeyHints.AllHelp.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
        };
        Console.WriteLine(schema.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}

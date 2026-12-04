using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

public class ResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private ResolveResult Run(string path) => new RecipeResolver(_root).Resolve(File.ReadAllText(path), path);

    private const string Runtime = """
        name: P
        kind: runtime
        versions:
          "1":
            options:
              debug:
                environment:
                  X: "1"
              slim:
                dlls: [a.dll]
        """;

    [Fact]
    public void Child_overrides_scalars_and_scripts_append()
    {
        Write("base.yml", "name: b\nenvironment:\n  A: \"1\"\n  B: \"1\"\nscripts:\n  before_launch:\n    - run: echo base\n");
        var child = Write("child.yml", "name: c\nuses:\n  - recipe: base\nenvironment:\n  B: \"2\"\nscripts:\n  before_launch:\n    - run: echo child\n");
        var r = Run(child);
        Assert.False(r.HasErrors);
        Assert.Empty(r.Diagnostics);
        Assert.Equal("2", r.Effective.Single(e => e.Path == "environment.B").Last.Text);
        Assert.Equal("base.yml", Path.GetFileName(r.Effective.Single(e => e.Path == "environment.A").Last.File));
        Assert.Equal(new[] { "run echo base", "run echo child" }, r.Effective.Single(e => e.Path == "scripts.before_launch").Values.Select(v => v.Text));
    }

    [Fact]
    public void An_installer_step_is_read_with_its_arguments()
    {
        var p = Write("i.yml", "name: i\nsetup:\n  - download:\n      url: https://x/y.exe\n      sha256: " + new string('a', 64) + "\n      as: y.exe\n  - install_from_file: y.exe\n    arguments: --lang=enUS --quiet\n");
        var r = Run(p);
        Assert.False(r.HasErrors);
        var i = Assert.Single(r.Installs);
        Assert.Equal("y.exe", i.File);
        Assert.Equal(new[] { "--lang=enUS", "--quiet" }, i.Arguments);
        Assert.True(Run(Write("j.yml", "name: j\nsetup:\n  - install_from_file: sub/y.exe\n")).HasErrors);
    }

    private ResolveResult Reg(string body) => Run(Write("r.yml", "name: r\nregistry:\n  HKCU\\Software\\X:\n" + body));

    [Fact]
    public void Registry_numbers_are_dwords_and_text_stays_text()
    {
        var r = Reg("    Num: { dword: 2 }\n    Hex: { dword: 0x10 }\n    Text: \"2\"\n    Word: Y\n");
        Assert.False(r.HasErrors);
        var e = r.Effective.ToDictionary(x => x.Path, x => x.Last);
        Assert.Equal(("2", "dword"), (e[@"registry[HKCU\Software\X].Num"].Text, e[@"registry[HKCU\Software\X].Num"].Kind));
        Assert.Equal("16", e[@"registry[HKCU\Software\X].Hex"].Text);
        Assert.Null(e[@"registry[HKCU\Software\X].Text"].Kind);
        Assert.Null(e[@"registry[HKCU\Software\X].Word"].Kind);
        Assert.Equal("2 (dword)", e[@"registry[HKCU\Software\X].Num"].Display);
    }

    [Fact]
    public void A_bare_registry_number_must_say_what_it_is()
    {
        var r = Reg("    Num: 2\n");
        var d = Assert.Single(r.Diagnostics, x => x.Severity == Severity.Error);
        Assert.Contains("say which", d.Message);
        Assert.Contains("{ dword: 2 }", d.Hint);
        Assert.Contains("\"2\"", d.Hint);
    }

    [Theory]
    [InlineData("{ dword: abc }")]
    [InlineData("{ dword: -1 }")]
    [InlineData("{ dword: 4294967296 }")]
    [InlineData("{ dword: 0xZZ }")]
    public void Bad_dword_numbers_are_errors(string value) => Assert.True(Reg($"    N: {value}\n").HasErrors);

    [Fact]
    public void A_misspelled_registry_type_gets_a_hint()
    {
        var r = Reg("    N: { dwrod: 2 }\n");
        var d = Assert.Single(r.Diagnostics, x => x.Severity == Severity.Error);
        Assert.Contains("did you mean", d.Hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dword", d.Hint);
    }

    [Fact]
    public void Script_text_inside_the_recipe_is_accepted()
    {
        var p = Write("s.yml", "name: s\nscripts:\n  after_setup:\n    - name: Tweaks\n      run: |\n        wine reg add X /f\n        echo done\n");
        var r = Run(p);
        Assert.False(r.HasErrors);
        Assert.Empty(r.Diagnostics);
    }

    [Theory]
    [InlineData("scripts/apply.sh")]
    [InlineData("tweaks.sh")]
    [InlineData("/usr/local/bin/x")]
    public void Script_pointing_at_a_file_is_an_error_with_a_fix(string target)
    {
        var p = Write("s.yml", $"name: s\nscripts:\n  after_setup:\n    - run: {target}\n");
        var r = Run(p);
        Assert.True(r.HasErrors);
        var d = r.Diagnostics.Single(x => x.Severity == Severity.Error);
        Assert.Contains("loose file", d.Message);
        Assert.Contains("run: |", d.Hint);
    }

    [Fact]
    public void Script_without_commands_is_an_error()
    {
        var p = Write("s.yml", "name: s\nscripts:\n  after_setup:\n    - name: Empty\n");
        Assert.True(Run(p).HasErrors);
    }

    [Theory]
    [InlineData("exit 0", false)]
    [InlineData("echo hi\necho there", false)]
    [InlineData("tweaks.sh", true)]
    [InlineData("a/b", true)]
    public void File_path_detection(string text, bool isPath) =>
        Assert.Equal(isPath, RecipeResolver.LooksLikeFilePath(text));

    [Fact]
    public void Loop_is_explained_in_plain_language()
    {
        var a = Write("a.yml", "name: a\nuses:\n  - recipe: b\n");
        Write("b.yml", "name: b\nuses:\n  - recipe: a\n");
        var d = Assert.Single(Run(a).Diagnostics, d => d.Severity == Severity.Error);
        Assert.Contains("loop: a → b → a", d.Message);
    }

    [Fact]
    public void Missing_recipe_lists_available_ones_and_line()
    {
        Write("other.yml", "name: o\n");
        var a = Write("a.yml", "name: a\nuses:\n  - recipe: othr\n");
        var d = Assert.Single(Run(a).Diagnostics);
        Assert.Equal(3, d.Line);
        Assert.Contains("Did you mean 'other'?", d.Hint);
    }

    [Fact]
    public void Runtime_options_are_applied_and_validated()
    {
        Write("runtimes/p.yml", Runtime);
        var a = Write("a.yml", "name: a\nuses:\n  - runtime: p\n    version: \"1\"\n    options:\n      - debug\n      - slimm\n");
        var r = Run(a);
        Assert.Equal("1", r.Effective.Single(e => e.Path == "environment.X").Last.Text);
        Assert.Equal("1 (debug, slimm)", r.Effective.Single(e => e.Path == "runtimes.p").Last.Text);
        var d = Assert.Single(r.Diagnostics);
        Assert.Contains("'slimm'", d.Message);
        Assert.Contains("Did you mean 'slim'?", d.Hint);
    }

    [Fact]
    public void Unknown_version_lists_known_versions()
    {
        Write("runtimes/p.yml", Runtime);
        var a = Write("a.yml", "name: a\nuses:\n  - runtime: p\n    version: \"9\"\n");
        Assert.Contains("Available versions: 1", Assert.Single(Run(a).Diagnostics).Hint);
    }

    [Fact]
    public void Uses_item_needs_recipe_or_runtime_and_version()
    {
        var a = Write("a.yml", "name: a\nuses:\n  - version: \"1\"\n  - runtime: p\n  - just-a-string\n");
        Assert.Equal(3, Run(a).Diagnostics.Count(d => d.Severity == Severity.Error));
    }

    [Fact]
    public void Old_names_say_what_they_were_renamed_to()
    {
        var a = Write("a.yml", "name: a\nincludes: []\nenv:\n  A: \"1\"\nlaunch:\n  target: x\nwine:\n  arch: 64-bit\n");
        var msgs = Run(a).Diagnostics.Select(d => d.Message).ToList();
        Assert.Contains("'includes' has been renamed to 'uses'.", msgs);
        Assert.Contains("'env' has been renamed to 'environment'.", msgs);
        Assert.Contains("'target' has been renamed to 'program'.", msgs);
        Assert.Contains("'arch' has been renamed to 'architecture'.", msgs);
    }

    [Fact]
    public void Typo_suggests_the_right_key()
    {
        var a = Write("a.yml", "name: a\nenvrionment:\n  A: \"1\"\n");
        var d = Assert.Single(Run(a).Diagnostics);
        Assert.Equal("Did you mean 'environment'?", d.Hint);
    }

    [Fact]
    public void Missing_name_loose_script_and_bad_dll_value_are_reported()
    {
        var a = Write("a.yml", "dll_overrides:\n  d3d12: yes\nscripts:\n  after_exit:\n    - run: nope.sh\n");
        var msgs = Run(a).Diagnostics.Select(d => d.Message).ToList();
        Assert.Contains(msgs, m => m.Contains("no name"));
        Assert.Contains(msgs, m => m.Contains("'yes' isn't a known way"));
        Assert.Contains(msgs, m => m.Contains("'nope.sh' points at a loose file"));
    }

    [Fact]
    public void Bad_yaml_gets_a_friendly_message()
    {
        var a = Write("a.yml", "name: a\n  broken: [\n");
        Assert.Contains("can't be read", Assert.Single(Run(a).Diagnostics).Message);
    }
}

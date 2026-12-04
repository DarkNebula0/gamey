using System.Diagnostics;
using System.Text;

namespace Gamey.Core.Util;

public sealed record ProcResult(int ExitCode, string Stdout, string Stderr)
{
    public bool Ok => ExitCode == 0;
    /// <summary>The most useful few lines of output for an error message.</summary>
    public string Tail(int lines = 6)
    {
        var all = (Stderr.Length > 0 ? Stderr : Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("\n", all.TakeLast(lines));
    }
}

/// <summary>
/// Runs a program and captures its output. Never throws for a program that can't start.
/// Every await uses ConfigureAwait(false): <see cref="Run"/> blocks, and when it is called from a UI thread the
/// continuation must not try to resume on that same (blocked) thread.
/// </summary>
public static class Proc
{
    public static async Task<ProcResult> RunAsync(string file, IEnumerable<string> args, string? workDir = null,
        IReadOnlyDictionary<string, string>? env = null, string? stdin = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workDir is not null) psi.WorkingDirectory = workDir;
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;

        using var p = new Process { StartInfo = psi };
        var so = new StringBuilder(); var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (se) se.AppendLine(e.Data); };
        try { p.Start(); }
        catch (Exception ex) { return new ProcResult(-1, "", $"Could not start {file}: {ex.Message}"); }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (stdin is not null) { await p.StandardInput.WriteAsync(stdin).ConfigureAwait(false); p.StandardInput.Close(); }
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        p.WaitForExit();
        return new ProcResult(p.ExitCode, so.ToString(), se.ToString());
    }

    public static ProcResult Run(string file, IEnumerable<string> args, string? workDir = null,
        IReadOnlyDictionary<string, string>? env = null, string? stdin = null) =>
        RunAsync(file, args, workDir, env, stdin).GetAwaiter().GetResult();

    /// <summary>
    /// Runs a program, handing every output line (stdout and stderr, in arrival order) to <paramref name="onLine"/>.
    /// Cancelling kills the whole process tree. Returns the exit code, or -1 when the program can't start.
    /// </summary>
    public static async Task<int> RunStreamingAsync(string file, IEnumerable<string> args, string workDir,
        IReadOnlyDictionary<string, string> env, Action<string> onLine, bool inheritEnvironment = false, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!inheritEnvironment) psi.Environment.Clear();
        foreach (var (k, v) in env) psi.Environment[k] = v;

        using var p = new Process { StartInfo = psi };
        var gate = new object();
        void Line(string? l) { if (l is not null) lock (gate) onLine(l); }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        try { p.Start(); }
        catch (Exception ex) { Line($"Could not start {file}: {ex.Message}"); return -1; }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        p.WaitForExit();   // flush the last output lines
        return p.ExitCode;
    }
}

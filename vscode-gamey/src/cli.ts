// Finding and running the gamey program. Quick commands are spawned and their output goes to the "Gamey" channel;
// long ones (install, engine build, start with warm-up …) run as VS Code tasks, so their progress shows in the
// terminal panel and Ctrl+C works there.

import * as cp from "child_process";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import * as vscode from "vscode";

export let output: vscode.OutputChannel;
export function setOutput(o: vscode.OutputChannel) {
  output = o;
}

/** The gamey program: the setting, a build in the workspace, Gamey.app, or the PATH. */
export function findCli(): string | undefined {
  const configured = vscode.workspace.getConfiguration("gamey").get<string>("cliPath", "").trim();
  if (configured) return configured.replace(/^~(?=\/)/, os.homedir());
  for (const folder of vscode.workspace.workspaceFolders ?? []) {
    for (const config of ["Debug", "Release"]) {
      const bin = path.join(folder.uri.fsPath, "src", "Gamey.Cli", "bin", config);
      if (!fs.existsSync(bin)) continue;
      for (const tfm of fs.readdirSync(bin).sort().reverse()) {
        const exe = path.join(bin, tfm, "Gamey.Cli");
        if (fs.existsSync(exe)) return exe;
      }
    }
  }
  for (const app of ["/Applications/Gamey.app", path.join(os.homedir(), "Applications", "Gamey.app")]) {
    const exe = path.join(app, "Contents", "MacOS", "gamey");
    if (fs.existsSync(exe)) return exe;
  }
  const which = cp.spawnSync("/bin/sh", ["-lc", "command -v gamey"], { encoding: "utf8" });
  return which.status === 0 && which.stdout.trim() ? which.stdout.trim() : undefined;
}

/** The recipes folder a file is in (the nearest folder called "recipes" above it). */
export function recipesRootOf(file: string): string | undefined {
  let dir = path.dirname(file);
  while (dir !== path.dirname(dir)) {
    if (path.basename(dir) === "recipes") return dir;
    dir = path.dirname(dir);
  }
  return undefined;
}

/** The workspace's recipes folder (one with features/ inside), so the CLI and the editor read the same recipes. */
export function workspaceRecipes(): string | undefined {
  for (const folder of vscode.workspace.workspaceFolders ?? []) {
    const r = path.join(folder.uri.fsPath, "recipes");
    if (fs.existsSync(path.join(r, "features"))) return r;
  }
  return undefined;
}

export function cliEnv(): { [key: string]: string } {
  const env: { [key: string]: string } = {};
  for (const [k, v] of Object.entries(process.env)) if (v !== undefined) env[k] = v;
  const recipes = workspaceRecipes();
  if (recipes) env.GAMEY_RECIPES = recipes;
  return env;
}

export class CliError extends Error {
  constructor(message: string, readonly output: string) {
    super(message);
  }
}

/** Runs gamey and returns its standard output; throws CliError with its last lines when it fails. */
export function run(args: string[], timeoutMs = 120_000): Promise<string> {
  const cli = findCli();
  if (!cli) return Promise.reject(new CliError("The gamey program wasn't found.", ""));
  return new Promise((resolve, reject) => {
    cp.execFile(cli, args, { env: cliEnv(), timeout: timeoutMs, maxBuffer: 32 * 1024 * 1024 }, (err, stdout, stderr) => {
      if (err) {
        const text = (stderr || stdout || err.message).trim();
        const last = text.split("\n").filter((l) => l.trim()).slice(-1)[0] ?? err.message;
        reject(new CliError(last, `$ gamey ${args.join(" ")}\n${stdout}${stderr}`));
      } else resolve(stdout);
    });
  });
}

export async function runJson<T>(args: string[]): Promise<T> {
  return JSON.parse(await run([...args, "--json"])) as T;
}

/** A quick command: output to the Gamey channel, a notification when it fails. Returns whether it worked. */
export async function quick(title: string, args: string[]): Promise<boolean> {
  try {
    const out = await run(args);
    output.appendLine(`$ gamey ${args.join(" ")}\n${out}`);
    return true;
  } catch (e) {
    const err = e as CliError;
    output.appendLine(err.output || String(e));
    const pick = await vscode.window.showErrorMessage(`${title}: ${err.message}`, "Show output");
    if (pick) output.show(true);
    return false;
  }
}

/**
 * A long command as a task in the terminal panel. Resolves with its exit code when it ends (undefined if it couldn't
 * start). `reveal` false keeps the panel closed unless it fails.
 */
export async function task(title: string, args: string[], reveal = true): Promise<number | undefined> {
  const cli = findCli();
  if (!cli) {
    vscode.window.showErrorMessage("The gamey program wasn't found. Set gamey.cliPath, or build it: dotnet build src/Gamey.Cli");
    return undefined;
  }
  const t = new vscode.Task(
    { type: "gamey", command: args.join(" ") },
    vscode.TaskScope.Workspace,
    title,
    "gamey",
    new vscode.ProcessExecution(cli, args, { env: cliEnv() }),
  );
  t.presentationOptions = {
    reveal: reveal ? vscode.TaskRevealKind.Always : vscode.TaskRevealKind.Never,
    panel: vscode.TaskPanelKind.Dedicated,
    clear: true,
    showReuseMessage: false,
  };
  const execution = await vscode.tasks.executeTask(t);
  return new Promise((resolve) => {
    const sub = vscode.tasks.onDidEndTaskProcess(async (e) => {
      if (e.execution !== execution) return;
      sub.dispose();
      if (e.exitCode !== 0 && !reveal) {
        const pick = await vscode.window.showErrorMessage(`${title} failed (exit code ${e.exitCode}).`, "Show");
        if (pick) await vscode.commands.executeCommand("workbench.action.terminal.focus");
      }
      resolve(e.exitCode);
    });
  });
}

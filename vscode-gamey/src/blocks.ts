// "Edit in its own tab": the code inside a recipe (C, Swift, shell) is written to a real file under .gamey-edit/ in
// the workspace, opened beside the recipe with full language support, and written back into the YAML on every save.
// A patch's diff is edited as the Wine source files it changes (gamey patch edit / save).

import * as cp from "child_process";
import * as fs from "fs";
import * as path from "path";
import * as vscode from "vscode";
import { LanguageClient } from "vscode-languageclient/node";
import { CliError, output, quick, recipesRootOf, run } from "./cli";
import { extract, findBlock, replacement } from "./blockText";

interface BlockArgs { uri: string; key: string; occurrence: number; languageId: string; extension: string; name: string; arch?: string; kind: string }
interface BlockEntry { yaml: string; key: string; occurrence: number; kind: string; arch?: string }
interface PatchWorkspace { workspace: string; patch: string; files: string[]; yaml: string }

export function registerBlocks(context: vscode.ExtensionContext, getClient: () => LanguageClient | undefined) {
  const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
  const editDir = root ? path.join(root, ".gamey-edit") : undefined;
  const indexFile = editDir && path.join(editDir, "index.json");
  const index: Record<string, BlockEntry> = indexFile && fs.existsSync(indexFile) ? JSON.parse(fs.readFileSync(indexFile, "utf8")) : {};
  const saveIndex = () => { if (indexFile) fs.writeFileSync(indexFile, JSON.stringify(index, null, 2)); };
  const writing = new Set<string>();   // files we are writing ourselves (no ping-pong)

  // ---------------------------------------------------------------- code blocks

  const blockFile = (a: BlockArgs, yaml: string) => {
    const rr = recipesRootOf(yaml);
    const rel = rr ? path.relative(rr, yaml) : path.basename(yaml);
    const base = a.name !== a.key ? a.name : a.occurrence > 0 ? `${a.key}-${a.occurrence + 1}` : a.key;
    return path.join(editDir!, rel.replace(/\.ya?ml$/, ""), `${base}.${a.extension}`);
  };

  context.subscriptions.push(vscode.commands.registerCommand("gamey.editBlock", async (a: BlockArgs) => {
    if (!editDir) { vscode.window.showWarningMessage("Open the Gamey folder as a workspace to edit code in its own tab."); return; }
    const yamlUri = vscode.Uri.parse(a.uri);
    const doc = await vscode.workspace.openTextDocument(yamlUri);
    const lines = doc.getText().split(/\r?\n/);
    const b = findBlock(lines, a.key, a.occurrence);
    if (!b) { vscode.window.showErrorMessage(`Couldn't find the ${a.key} block any more.`); return; }
    const file = blockFile(a, yamlUri.fsPath);
    fs.mkdirSync(path.dirname(file), { recursive: true });
    writeGitignore(editDir);
    const code = extract(lines, b);
    if (!fs.existsSync(file) || fs.readFileSync(file, "utf8") !== code) { writing.add(file); fs.writeFileSync(file, code); }
    index[file] = { yaml: yamlUri.fsPath, key: a.key, occurrence: a.occurrence, kind: a.kind, arch: a.arch };
    saveIndex();
    await writeCompileFlags(file, editDir, a, getClient());
    const editor = await vscode.window.showTextDocument(vscode.Uri.file(file), { viewColumn: vscode.ViewColumn.Beside, preview: false });
    void editor;
    updateStatus();
  }));

  /** Puts a saved block file back into its recipe. */
  async function saveBack(doc: vscode.TextDocument) {
    const entry = index[doc.uri.fsPath];
    if (!entry) return;
    if (writing.delete(doc.uri.fsPath)) return;
    const yamlDoc = await vscode.workspace.openTextDocument(vscode.Uri.file(entry.yaml));
    const lines = yamlDoc.getText().split(/\r?\n/);
    const b = findBlock(lines, entry.key, entry.occurrence);
    if (!b) { vscode.window.showErrorMessage(`The ${entry.key} block isn't in ${path.basename(entry.yaml)} any more, so this can't be saved there.`); return; }
    const code = doc.getText();
    if (extract(lines, b) === code.replace(/\r\n/g, "\n").replace(/\n*$/, "\n")) return;   // nothing new
    const newLines = replacement(lines, b, code);
    const edit = new vscode.WorkspaceEdit();
    const endLine = yamlDoc.lineAt(b.end);
    edit.replace(yamlDoc.uri, new vscode.Range(b.header, 0, b.end, endLine.text.length), newLines.join("\n"));
    if (!(await vscode.workspace.applyEdit(edit))) { vscode.window.showErrorMessage(`Couldn't write into ${path.basename(entry.yaml)}.`); return; }
    await yamlDoc.save();
    vscode.window.setStatusBarMessage(`$(check) Saved into ${path.basename(entry.yaml)}`, 3000);
  }

  /** A recipe was saved: refresh its block files that have no unsaved edits. */
  function refreshFrom(yaml: vscode.TextDocument) {
    const lines = yaml.getText().split(/\r?\n/);
    for (const [file, e] of Object.entries(index)) {
      if (e.yaml !== yaml.uri.fsPath || !fs.existsSync(file)) continue;
      const open = vscode.workspace.textDocuments.find((d) => d.uri.fsPath === file);
      if (open?.isDirty) continue;
      const b = findBlock(lines, e.key, e.occurrence);
      if (!b) continue;
      const code = extract(lines, b);
      if (fs.readFileSync(file, "utf8") !== code) { writing.add(file); fs.writeFileSync(file, code); }
    }
  }

  // ---------------------------------------------------------------- patches

  const patchWorkspaces = new Map<string, PatchWorkspace>();
  const before = new (class implements vscode.TextDocumentContentProvider {
    provideTextDocumentContent(uri: vscode.Uri): string {
      const { workspace, file } = JSON.parse(uri.query) as { workspace: string; file: string };
      const r = cp.spawnSync("/usr/bin/git", ["show", `HEAD^:${file}`], { cwd: workspace, encoding: "utf8", maxBuffer: 64 * 1024 * 1024 });
      return r.status === 0 ? r.stdout : "";   // a file the patch adds didn't exist before
    }
  })();
  context.subscriptions.push(vscode.workspace.registerTextDocumentContentProvider("gamey-before", before));

  context.subscriptions.push(vscode.commands.registerCommand("gamey.editPatch", async (a: BlockArgs) => {
    const patch = a.name;
    const ws = await vscode.window.withProgress(
      { location: vscode.ProgressLocation.Notification, title: `Opening ${patch} in the Wine source`, cancellable: false },
      async (p) => {
        p.report({ message: "the first time this unpacks the source (about 10 s)" });
        try { return JSON.parse(await run(["patch", "edit", patch, "--json"], 15 * 60_000)) as PatchWorkspace; }
        catch (e) { vscode.window.showErrorMessage(`${patch}: ${(e as CliError).message}`); output.appendLine((e as CliError).output ?? String(e)); return undefined; }
      });
    if (!ws) return;
    patchWorkspaces.set(ws.workspace, ws);
    const files = ws.files.length === 1 ? ws.files : (await vscode.window.showQuickPick(["All files", ...ws.files], { placeHolder: `${patch} changes ${ws.files.length} files. Which to open?` }) === "All files" ? ws.files : []);
    for (const f of files.length ? files : ws.files.slice(0, 1)) {
      const left = vscode.Uri.from({ scheme: "gamey-before", path: "/" + f, query: JSON.stringify({ workspace: ws.workspace, file: f }) });
      const right = vscode.Uri.file(path.join(ws.workspace, f));
      await vscode.commands.executeCommand("vscode.diff", left, right, `${path.basename(f)}: before ↔ with ${patch} (edit on the right)`, { preview: false });
    }
    vscode.window.showInformationMessage(`Edit the right side. Every save writes the change back into patches/${patch}.yml (diff and sha256).`);
  }));

  let patchQueue = Promise.resolve();
  function savePatch(doc: vscode.TextDocument) {
    const ws = [...patchWorkspaces.values()].find((w) => doc.uri.fsPath.startsWith(w.workspace + path.sep));
    if (!ws) return;
    patchQueue = patchQueue.then(async () => {
      if (await quick(`Save ${ws.patch}`, ["patch", "save", ws.patch]))
        vscode.window.setStatusBarMessage(`$(check) ${ws.patch}.yml updated (raise its version: when what it does changed, and rebuild the engine)`, 6000);
    });
  }

  // ---------------------------------------------------------------- events and status bar

  context.subscriptions.push(
    vscode.workspace.onDidSaveTextDocument((doc) => {
      if (index[doc.uri.fsPath]) void saveBack(doc);
      else if (doc.languageId === "yaml") refreshFrom(doc);
      else savePatch(doc);
    }),
  );

  const status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 100);
  context.subscriptions.push(status);
  function updateStatus() {
    const f = vscode.window.activeTextEditor?.document.uri.fsPath;
    const e = f ? index[f] : undefined;
    const ws = f ? [...patchWorkspaces.values()].find((w) => f.startsWith(w.workspace + path.sep)) : undefined;
    if (e) {
      const rr = recipesRootOf(e.yaml);
      status.text = `$(link) saves into ${rr ? path.relative(rr, e.yaml) : path.basename(e.yaml)}`;
      status.tooltip = "This file is a copy of a code block in the recipe. Every save puts it back there. Click to open the recipe.";
      status.command = { command: "vscode.open", title: "Open recipe", arguments: [vscode.Uri.file(e.yaml)] };
      status.show();
    } else if (ws) {
      status.text = `$(link) saves into patches/${ws.patch}.yml`;
      status.tooltip = "Wine source with this patch applied. Every save turns the change back into the patch.";
      status.command = { command: "vscode.open", title: "Open patch", arguments: [vscode.Uri.file(ws.yaml)] };
      status.show();
    } else status.hide();
  }
  context.subscriptions.push(vscode.window.onDidChangeActiveTextEditor(updateStatus));
  updateStatus();
}

function writeGitignore(dir: string) {
  fs.mkdirSync(dir, { recursive: true });
  const f = path.join(dir, ".gitignore");
  if (!fs.existsSync(f)) fs.writeFileSync(f, "# Copies of code blocks from recipes, made by the Gamey extension. The recipe is the original.\n*\n");
}

/**
 * How the copies are compiled, so the C/C++ extension (compile_commands.json) and clangd (compile_flags.txt) check
 * the code the way Gamey builds it: Mac libraries for x86_64 with the macOS SDK, Windows programs with mingw's headers.
 */
async function writeCompileFlags(file: string, editDir: string, a: BlockArgs, client: LanguageClient | undefined) {
  const dir = path.dirname(file);
  let flags: string[] | undefined;
  if (a.kind === "MacC") {
    const sdk = cp.spawnSync("/usr/bin/xcrun", ["--show-sdk-path"], { encoding: "utf8" }).stdout.trim();
    flags = ["-xc", "-arch", a.arch ?? "x86_64", "-Wall", ...(sdk ? ["-isysroot", sdk] : [])];
  } else if (a.kind === "WindowsC") {
    let mingw: string | undefined;
    try { mingw = ((await client?.sendRequest("gamey/toolchain", {})) as { mingw?: string } | undefined)?.mingw; } catch { /* no server */ }
    const sysroot = mingw ? path.join(path.dirname(path.dirname(mingw)), "x86_64-w64-mingw32") : undefined;
    flags = ["-xc", "--target=x86_64-w64-mingw32", "-Wall", ...(sysroot && fs.existsSync(sysroot) ? ["-isystem", path.join(sysroot, "include")] : [])];
  }
  if (!flags) return;
  fs.writeFileSync(path.join(dir, "compile_flags.txt"), flags.join("\n") + "\n");
  const dbFile = path.join(editDir, "compile_commands.json");
  let db: { directory: string; file: string; arguments: string[] }[] = [];
  try { db = JSON.parse(fs.readFileSync(dbFile, "utf8")); } catch { /* new */ }
  db = db.filter((e) => e.file !== file && fs.existsSync(e.file));
  db.push({ directory: dir, file, arguments: ["clang", ...flags.filter((f) => f !== "-xc"), "-c", file] });
  fs.writeFileSync(dbFile, JSON.stringify(db, null, 2));
}

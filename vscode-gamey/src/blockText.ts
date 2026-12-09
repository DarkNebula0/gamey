// Finding a code block (`key: |`) in a recipe's lines, taking its code out without the indentation, and putting
// edited code back in. Pure functions, so they can be tested without VS Code.

export interface BlockPlace {
  /** 0-based line of `key: |`. */
  header: number;
  /** Column where the key starts (after `- `). */
  keyCol: number;
  /** Columns the code is indented by. */
  indent: number;
  /** First and last line of the code (last = header when the block is empty). */
  start: number;
  end: number;
}

function headerRe(key: string) {
  return new RegExp(`^(\\s*)(-\\s+)?${key.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}\\s*:\\s*\\|([-+]?)([1-9]?)([-+]?)\\s*(#.*)?$`);
}

const indentOf = (l: string) => l.length - l.trimStart().length;

/** The occurrence-th (0-based) `key: |` block in the lines, or undefined. */
export function findBlock(lines: string[], key: string, occurrence: number): BlockPlace | undefined {
  const re = headerRe(key);
  let seen = -1;
  for (let i = 0; i < lines.length; i++) {
    const m = re.exec(lines[i]);
    if (!m || ++seen !== occurrence) continue;
    const keyCol = m[1].length + (m[2]?.length ?? 0);
    const digit = m[4] ? Number(m[4]) : 0;
    let indent = digit ? keyCol + digit : -1;
    let end = i;
    for (let j = i + 1; j < lines.length; j++) {
      const l = lines[j];
      if (l.trim() === "") continue;
      const ind = indentOf(l);
      if (indent < 0) {
        if (ind <= keyCol) break;
        indent = ind;
      }
      if (ind < indent) break;
      end = j;
    }
    if (indent < 0) indent = keyCol + 2;
    return { header: i, keyCol, indent, start: i + 1, end };
  }
  return undefined;
}

/** The code of a block, without its indentation, ending in one newline (as a file would). */
export function extract(lines: string[], b: BlockPlace): string {
  if (b.end < b.start) return "";
  const out: string[] = [];
  for (let i = b.start; i <= b.end; i++) {
    const l = lines[i];
    out.push(l.length <= b.indent && l.trim() === "" ? "" : l.slice(b.indent));
  }
  return out.join("\n") + "\n";
}

/**
 * The lines that replace header..end of the block for new code: the header (with an indentation indicator when the
 * code starts with a space, which YAML would otherwise read as more indentation) and the code, indented.
 */
export function replacement(lines: string[], b: BlockPlace, code: string): string[] {
  const body = code.replace(/\r\n/g, "\n").replace(/\n+$/, "");
  const codeLines = body === "" ? [] : body.split("\n");
  const pad = " ".repeat(b.indent);
  const firstReal = codeLines.find((l) => l.trim() !== "");
  let header = lines[b.header];
  const needsDigit = !!firstReal && /^[ ]/.test(firstReal);
  const keyEnd = header.indexOf("|", header.indexOf(":"));
  if (keyEnd >= 0) {
    const tail = header.slice(keyEnd + 1).match(/^([-+]?)([1-9]?)([-+]?)(.*)$/)!;
    const chomp = tail[1] || tail[3];
    const digit = needsDigit ? String(b.indent - b.keyCol) : "";
    header = header.slice(0, keyEnd + 1) + chomp + digit + tail[4];
  }
  return [header, ...codeLines.map((l) => (l === "" ? "" : pad + l))];
}

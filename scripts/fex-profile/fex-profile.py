#!/usr/bin/env python3
"""Profile a 32-bit x86 game running under FEX-Emu in Wine on Apple silicon.

Start the game with FEX's perf map on, then run this while the phase you care about is on screen:

    gamey start <bottle> --env FEX_BLOCKJITNAMING=1 --env FEX_GLOBALJITNAMING=1
    scripts/fex-profile/fex-profile.py --pid <game pid> --seconds 5 \
        --exe-map "<game folder>/Game.map" --label race

It runs `sample` on the process and attributes every sampled address to
  - a named guest function (FEX's /tmp/perf-<pid>.map gives `module+offset`; an MSVC .map file names the game's own code),
  - a FEX native function (the hot spots lie inside libwow64fex.dll, which carries DWARF: llvm-symbolizer names them,
    e.g. FEXCore::CPU::OpHandlers<F80Add>), or
  - a Wine/macOS function (named by `sample` itself).
Output: per thread the share of running vs waiting samples, then the top entries of each kind.
Needs: macOS `sample` and `vmmap`, llvm-symbolizer (llvm-mingw's bin folder or LLVM_SYMBOLIZER).
"""
import argparse, bisect, collections, os, re, shutil, subprocess, sys, tempfile

FEX_IMAGE_BASE = 0x180000000


def load_perf_map(path):
    rows = []
    for line in open(path, errors="replace"):
        p = line.split(" ", 2)
        if len(p) < 3:
            continue
        try:
            rows.append((int(p[0], 16), int(p[1], 16), p[2].strip()))
        except ValueError:
            pass
    rows.sort()
    return rows, [r[0] for r in rows]


def lookup(rows, starts, addr):
    i = bisect.bisect_right(starts, addr) - 1
    fallback = None
    for k in range(i, max(i - 400, -1), -1):
        a, s, n = rows[k]
        if a <= addr < a + s:
            if "FEXJIT" not in n and not n.startswith("Dispatch"):
                return n
            fallback = fallback or n
    return fallback


def load_msvc_map(path):
    """Public symbols sorted by address: (va, name). Undecorated names are left as they are."""
    syms, on = [], False
    for line in open(path, errors="replace"):
        if "Publics by Value" in line:
            on = True
            continue
        m = re.match(r"\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})\s", line) if on else None
        if m:
            syms.append((int(m.group(2), 16), m.group(1)))
    syms.sort()
    return syms, [s[0] for s in syms]


def vmmap_image(pid, name):
    """Lowest and highest address of the mappings of a file whose path contains `name`."""
    out = subprocess.run(["vmmap", str(pid)], capture_output=True, text=True).stdout
    lo, hi = None, None
    for line in out.splitlines():
        if name in line:
            m = re.search(r"\b([0-9a-f]{9,12})-([0-9a-f]{9,12})\b", line)
            if m:
                a, b = int(m.group(1), 16), int(m.group(2), 16)
                lo = a if lo is None else min(lo, a)
                hi = b if hi is None else max(hi, b)
    return lo, hi


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--seconds", type=int, default=5)
    ap.add_argument("--exe-map", help="MSVC .map file of the game's executable")
    ap.add_argument("--exe-name", default="tmforever.exe", help="module name as it appears in the perf map (lowercase)")
    ap.add_argument("--exe-base", type=lambda x: int(x, 0), default=0x400000)
    ap.add_argument("--fex-dll", help="libwow64fex.dll of the engine, for naming FEX's own hot functions")
    ap.add_argument("--label", default="profile")
    ap.add_argument("--top", type=int, default=15)
    ap.add_argument("--keep", help="folder to keep the raw sample and perf map in")
    a = ap.parse_args()

    work = a.keep or tempfile.mkdtemp(prefix="fexprof-")
    os.makedirs(work, exist_ok=True)
    sample = os.path.join(work, f"{a.label}.sample.txt")
    subprocess.run(["sample", str(a.pid), str(a.seconds), "-file", sample], capture_output=True)
    perf = f"/tmp/perf-{a.pid}.map"
    if not os.path.exists(perf):
        sys.exit(f"{perf} not found: start the game with FEX_BLOCKJITNAMING=1 FEX_GLOBALJITNAMING=1")
    shutil.copy(perf, os.path.join(work, f"{a.label}.perf.map"))
    rows, starts = load_perf_map(perf)
    exe_syms, exe_starts = load_msvc_map(a.exe_map) if a.exe_map else ([], [])
    fex_lo, fex_hi = vmmap_image(a.pid, "libwow64fex.dll")
    symbolizer = os.environ.get("LLVM_SYMBOLIZER") or shutil.which("llvm-symbolizer")
    if not symbolizer:
        for cand in sorted(os.popen("ls /Volumes/*/Gamey/toolchains/llvm-mingw-*/bin/llvm-symbolizer 2>/dev/null").read().split()):
            symbolizer = cand

    lines = open(sample, errors="replace").read().split("\n")
    heads = [i for i, l in enumerate(lines) if re.match(r"    \d+ Thread_", l)] + [len(lines)]
    guest, fex, native = collections.Counter(), collections.Counter(), collections.Counter()
    fex_addrs = collections.Counter()
    threads = []
    wait_re = re.compile(r"(syscall_dispatcher|NtDelayExecution|server_|mach_msg|kevent|__psynch|__workq|__ulock|semwait|_dispatch_workloop|__select|poll\b|read\b)")
    for s, e in zip(heads, heads[1:]):
        blk = lines[s:e]
        total = int(blk[0].split()[0])
        # self time of every frame: its count minus its direct children's counts (depth = column of the count)
        frames = []
        for l in blk[1:]:
            m = re.match(r"([ +!:|]*)(\d+) (.*)$", l)
            if m:
                frames.append([len(m.group(1)), int(m.group(2)), m.group(3), 0])
        for i, f in enumerate(frames):
            j = i + 1
            while j < len(frames) and frames[j][0] > f[0]:
                j += 1
            # direct children = the next lines whose depth is the smallest depth greater than f's
            depths = [frames[k][0] for k in range(i + 1, j)]
            if depths:
                d = min(depths)
                kids = sum(frames[k][1] for k in range(i + 1, j) if frames[k][0] == d)
            f[3] = f[1] - kids
        run = wait = 0
        for _, cnt, text, selfn in frames:
            if selfn <= 0:
                continue
            m = re.match(r"\?\?\?  \(in <unknown binary>\)  \[(0x[0-9a-f]+)\]", text)
            if m:
                addr = int(m.group(1), 16)
                run += selfn
                if fex_lo and fex_lo <= addr < fex_hi:
                    fex_addrs[addr - fex_lo] += selfn
                    continue
                name = lookup(rows, starts, addr) or "unmapped"
                name = re.sub(r" \(0x[0-9a-f]+\)", "", name)
                mod, _, off = name.rpartition("+")
                if mod.lower().replace("\\", "/").endswith(a.exe_name) and exe_syms and off.startswith("0x"):
                    va = a.exe_base + int(off, 16)
                    k = bisect.bisect_right(exe_starts, va) - 1
                    name = f"{a.exe_name}: {exe_syms[k][1]}" if k >= 0 else name
                guest[name.split("\\")[-1]] += selfn
                continue
            m2 = re.match(r"(\S+)\s+\(in ([^)]+)\)", text)
            if m2:
                if wait_re.search(m2.group(1)):
                    wait += selfn
                else:
                    run += selfn
                    native[f"{m2.group(1)} [{m2.group(2)}]"] += selfn
        threads.append((run, wait, total, blk[0].strip()[:60]))

    if fex_addrs and symbolizer and a.fex_dll:
        addrs = [hex(FEX_IMAGE_BASE + r) for r in fex_addrs]
        out = subprocess.run([symbolizer, f"--obj={a.fex_dll}", "--functions=short", "--no-inlines"] + addrs,
                             capture_output=True, text=True).stdout.split("\n\n")
        for (rva, n), sym in zip(fex_addrs.items(), out):
            fex[sym.split("\n")[0].strip() or hex(rva)] += n
    elif fex_addrs:
        for rva, n in fex_addrs.items():
            fex[f"libwow64fex.dll+{hex(rva)}"] += n

    print(f"== {a.label}: {a.seconds}s of pid {a.pid}  (raw files in {work})")
    print("threads (running / waiting of total samples):")
    for run, wait, total, head in sorted(threads, reverse=True)[:5]:
        print(f"  {run:6d} / {wait:6d} of {total:6d}  {head}")
    for title, c in (("guest code", guest), ("FEX native (libwow64fex.dll)", fex), ("Wine/macOS native", native)):
        tot = sum(c.values())
        print(f"\n{title}: {tot} samples")
        for name, n in c.most_common(a.top):
            print(f"  {n:6d} {100 * n / max(tot, 1):5.1f}%  {name[:130]}")


if __name__ == "__main__":
    main()

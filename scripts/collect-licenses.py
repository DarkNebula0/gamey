#!/usr/bin/env python3
"""Puts the license of everything Gamey.app carries into one folder, and fails when a package has none it knows.

    scripts/collect-licenses.py <Gamey.app> <output folder>

What is inside is read from the .deps.json files .NET writes. A package's own license files are copied from the NuGet
cache or .NET itself; for the ones that only name their license, the project's text is in licenses/ (see KNOWN).
"""
import json, os, shutil, subprocess, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
# package name (or its beginning, with a dot) -> file in licenses/
KNOWN = {
    "Avalonia": "Avalonia", "Avalonia.": "Avalonia", "MicroCom.Runtime": "MicroCom", "Tmds.DBus.Protocol": "Tmds.DBus", "YamlDotNet": "YamlDotNet",
    "MessagePack": "MessagePack-CSharp", "MessagePack.": "MessagePack-CSharp", "Mono.Cecil": "Mono.Cecil", "SharpGen.": "SharpGenTools",
    "Vortice.Mathematics": "Vortice.Mathematics", "Vortice.": "Vortice.Windows", "ZstdSharp.Port": "ZstdSharp", "K4os.Hash.xxHash": "K4os.Hash.xxHash",
    "System.CommandLine": "System.CommandLine", "Microsoft.NET.StringTools": "MSBuild-StringTools", "Microsoft.Data.Sqlite": "Microsoft.Data.Sqlite",
    "Microsoft.Data.Sqlite.": "Microsoft.Data.Sqlite", "SQLitePCLRaw.": "Apache-2.0", "Silk.NET.SPIRV.Cross.Native": "Apache-2.0",
}
# Never in the app: other terms than Gamey can keep, and nothing here needs them.
UNWANTED = ("AvaloniaUI.DiagnosticsSupport", "CUETools", "fmod", "FBXNative", "Ooz")


def main(app, out):
    os.makedirs(out, exist_ok=True)
    shutil.copy(os.path.join(ROOT, "LICENSE"), os.path.join(out, "Gamey.txt"))
    cache = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
    # The runtime of the .NET that builds is next to its SDK ("11.0.101 [/path/sdk]"), others are in the cache.
    sdk = subprocess.run(["dotnet", "--list-sdks"], capture_output=True, text=True, check=True).stdout.split("[")[-1].split("]")[0]
    packs = os.path.join(os.path.dirname(sdk), "packs")
    packages, wrong = set(), []
    for folder, _, files in os.walk(app):
        wrong += [f"{f} must not be in the app" for f in files if any(u.lower() in f.lower() for u in UNWANTED)]
        for f in files:
            if f.endswith(".deps.json"):
                with open(os.path.join(folder, f), encoding="utf-8-sig") as text:
                    packages |= {name for name, lib in json.load(text)["libraries"].items() if lib["type"] in ("package", "runtimepack")}
    for package in sorted(packages):
        name, version = package.removeprefix("runtimepack.").split("/")
        at = os.path.join(cache, name.lower(), version.lower())
        if not os.path.isdir(at):
            at = os.path.join(packs, name, version)
        own = [f for f in os.listdir(at) if "licen" in f.lower() or "notice" in f.lower()] if os.path.isdir(at) else []
        own = [f for f in own if os.path.isfile(os.path.join(at, f))]
        for f in own:
            shutil.copy(os.path.join(at, f), os.path.join(out, f"{name} {version} {os.path.splitext(f)[0]}.txt"))
        text = KNOWN.get(name) or next((KNOWN[k] for k in sorted(KNOWN, key=len, reverse=True) if k.endswith(".") and name.startswith(k)), None)
        if text:
            shutil.copy(os.path.join(ROOT, "licenses", text + ".txt"), os.path.join(out, text + ".txt"))
        elif not any("licen" in f.lower() for f in own):
            wrong.append(f"the license of {package} is unknown: check it, then add it to KNOWN in scripts/collect-licenses.py")
    if any(p.startswith("SixLabors.") for p in packages):   # licensed to open source projects under Apache 2.0
        shutil.copy(os.path.join(ROOT, "licenses", "Apache-2.0.txt"), os.path.join(out, "Apache-2.0.txt"))
    for w in wrong:
        print("✖ " + w)
    return 1 if wrong else 0


sys.exit(main(*sys.argv[1:3]))

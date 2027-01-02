#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Build a relocatable *development-only* arm64 native library closure.
No external network access; only the exact built bridge and installed
Homebrew dependency libraries are allowed. Fail on unresolved imports,
basename collisions or an unexpected architecture.
"""
from pathlib import Path
import argparse
import hashlib
import json
import re
import shutil
import subprocess

def run(*args):
    return subprocess.check_output([str(a) for a in args], text=True, stderr=subprocess.STDOUT)

def is_system(name):
    return name.startswith(("/usr/lib/", "/System/Library/"))

def dylib_id(path):
    lines = run("otool", "-D", path).splitlines()
    return lines[1].strip() if len(lines) > 1 else None

def imports(path):
    lines = run("otool", "-L", path).splitlines()[1:]
    result = []
    own_id = dylib_id(path)
    for line in lines:
        name = line.strip().split(" (compatibility version", 1)[0]
        if name and name != own_id:
            result.append(name)
    return list(dict.fromkeys(result))

def rpaths(path):
    out = run("otool", "-l", path)
    return list(dict.fromkeys(re.findall(r"^\s*path (.+?) \(offset \d+\)$", out, re.M)))

def within(path, root):
    return path == root or root in path.parents

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--bridge", required=True, type=Path)
    parser.add_argument("--dest", required=True, type=Path)
    parser.add_argument("--notices", required=True, type=Path)
    parser.add_argument("--brew", required=True, type=Path)
    parser.add_argument("--rpath", action="append", default=[], type=Path)
    args = parser.parse_args()
    root = args.bridge.resolve(strict=True)
    brew = args.brew.resolve(strict=True)
    cellar = (brew / "Cellar").resolve(strict=True)
    dest = args.dest.resolve()
    notices = args.notices.resolve()
    # Do not accept a path under the original build or package manager.
    if within(dest, root.parent) or within(dest, brew):
        raise SystemExit("Destination must be independent of native source and Homebrew.")
    dest.mkdir(parents=True, exist_ok=True)
    notices.mkdir(parents=True, exist_ok=True)
    if any(dest.iterdir()):
        raise SystemExit("Native destination must be empty.")
    graph = {}
    names = {}
    def resolve(name, loader):
        if name.startswith("@loader_path/"):
            choices = [loader.parent / name.removeprefix("@loader_path/")]
        elif name.startswith("@rpath/"):
            tail = name.removeprefix("@rpath/")
            directories = []
            for item in rpaths(loader):
                if item.startswith("@loader_path/"):
                    directories.append(loader.parent / item.removeprefix("@loader_path/"))
                elif item.startswith("/"):
                    directories.append(Path(item))
            choices = [p / tail for p in directories + args.rpath]
        elif name.startswith("/"):
            choices = [Path(name)]
        else:
            raise RuntimeError(f"Unrecognized import {name} in {loader.name}")
        valid = []
        for candidate in choices:
            if candidate.is_file():
                resolved = candidate.resolve(strict=True)
                if resolved == root or within(resolved, cellar):
                    if resolved not in valid:
                        valid.append(resolved)
        if len(valid) != 1:
            raise RuntimeError(f"Unresolved or ambiguous native import {name} in {loader.name}")
        return valid[0]

    def visit(path):
        if path in graph:
            return
        if not (path == root or within(path, cellar)):
            raise RuntimeError(f"Dependency outside exact build/Homebrew: {path.name}")
        name = path.name
        if name in names and names[name] != path:
            raise RuntimeError(f"Library name collision: {name}")
        names[name] = path
        graph[path] = {}
        for dep in imports(path):
            if is_system(dep):
                continue
            target = resolve(dep, path)
            graph[path][dep] = target
            visit(target)

    visit(root)
    if len(graph) < 3:
        raise RuntimeError("Unexpectedly small native dependency closure.")
    if not any(path.name.startswith("libcurl.") for path in graph):
        raise RuntimeError("The HTTP/WebSocket libcurl dependency was not found.")
    # Copy first, then rewrite all non-system references to exact sibling
    # paths. No DYLD_* environment or Homebrew paths needed by the bundle.
    for source in graph:
        target = dest / source.name
        architectures = run("lipo", "-archs", source).strip().split()
        if "arm64" not in architectures:
            raise RuntimeError(f"Non-arm64 dependency: {source.name}")
        if architectures == ["arm64"]:
            shutil.copy2(source, target)
        else:
            run("lipo", source, "-thin", "arm64", "-output", target)
        target.chmod(0o755)
    for source, edges in graph.items():
        target = dest / source.name
        for old, dependency in edges.items():
            run("install_name_tool", "-change", old, "@loader_path/" + dependency.name, target)
        if dylib_id(target):
            run("install_name_tool", "-id", "@loader_path/" + target.name, target)
        for old in rpaths(target):
            run("install_name_tool", "-delete_rpath", old, target)
        run("codesign", "--force", "--sign", "-", target)
        run("codesign", "--verify", "--strict", target)
    # Verify the rewritten closure independently, including architectures.
    for target in dest.iterdir():
        if run("lipo", "-archs", target).strip() != "arm64" or rpaths(target):
            raise RuntimeError(f"Unexpected architecture/rpath after relocation: {target.name}")
        for dependency in imports(target):
            if is_system(dependency):
                continue
            if not dependency.startswith("@loader_path/"):
                raise RuntimeError(f"Nonrelocatable import {dependency}")
            basename = dependency.removeprefix("@loader_path/")
            if "/" in basename or basename not in names or not (dest / basename).is_file():
                raise RuntimeError(f"Missing sibling import {dependency}")
    # Document exact origin and collect package-provided license evidence.
    # This is NOT a license-clearance assertion; missing notices are an
    # explicit blocker for publication, not grounds to skip dependency checks.
    packages = {}
    records = []
    for source in sorted(graph, key=lambda x: x.name):
        if source == root:
            origin = "Squadock source build (pinned upstream; see project notices)"
        else:
            parts = source.relative_to(cellar).parts
            if len(parts) < 3:
                raise RuntimeError(f"Unexpected Homebrew layout: {source.name}")
            formula, version = parts[:2]
            origin = formula + "/" + version
            packages[origin] = cellar / formula / version
        records.append({"library": source.name, "origin": origin,
                        "source_sha256": sha(source), "relocated_sha256": sha(dest / source.name)})
    missing = []
    for origin, package in sorted(packages.items()):
        candidates = [p for p in package.rglob("*")
                      if p.is_file() and not p.is_symlink() and
                      re.match(r"^(LICENSE|COPYING|NOTICE|COPYRIGHT)([._-].*|$)", p.name, re.I)
                      and p.stat().st_size <= 2 * 1024 * 1024]
        if not candidates:
            missing.append(origin)
            continue
        for item in candidates:
            relative = item.relative_to(package)
            target = notices / origin / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(item, target)
    manifest = {"development_only": True, "arm64": True, "libraries": records,
                "license_review_required": True, "missing_package_license_evidence": missing}
    (notices / "native-closure.json").write_text(json.dumps(manifest, indent=2) + "\n")
    print(f"Relocated {len(records)} arm64 libraries; unresolved imports: 0.")
    print("License evidence missing for:", ", ".join(missing) or "none (review still required)")

if __name__ == "__main__":
    main()

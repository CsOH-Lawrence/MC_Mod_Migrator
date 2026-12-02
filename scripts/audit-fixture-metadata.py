"""Read-only comparison against Python's TOML parser; never loads mod classes."""
import argparse
import io
import json
import re
import tomllib
import zipfile
from pathlib import Path


def manifest(zip_file):
    if "META-INF/MANIFEST.MF" not in zip_file.namelist():
        return {}
    text = zip_file.read("META-INF/MANIFEST.MF").decode("utf-8", errors="replace")
    text = re.sub(r"\r?\n ", "", text)
    return dict(line.split(": ", 1) for line in text.splitlines() if ": " in line)


def inspect_zip(zip_file, depth=0):
    names = set(zip_file.namelist())
    info = {"formats": [], "mods": [], "nested": [], "manifest": manifest(zip_file)}
    for filename in ("META-INF/neoforge.mods.toml", "META-INF/mods.toml"):
        if filename not in names:
            continue
        info["formats"].append(filename)
        raw = zip_file.read(filename).decode("utf-8-sig")
        parsed = tomllib.loads(raw)
        for mod in parsed.get("mods", []):
            version = str(mod.get("version", ""))
            if version == "${file.jarVersion}":
                version = info["manifest"].get("Implementation-Version", version)
            info["mods"].append({
                "id": mod.get("modId", ""), "name": mod.get("displayName", mod.get("modId", "")),
                "version": version, "format": filename,
                "headerHasComment": bool(re.search(r"^\s*\[\[mods\]\][ \t]*#", raw, re.M)),
            })
    for filename, key in (("fabric.mod.json", None), ("quilt.mod.json", "quilt_loader")):
        if filename not in names:
            continue
        info["formats"].append(filename)
        data = json.loads(zip_file.read(filename))
        mod = data[key] if key else data
        info["mods"].append({
            "id": mod.get("id", ""), "name": mod.get("name") or mod.get("metadata", {}).get("name", mod.get("id", "")),
            "version": mod.get("version", ""), "format": filename,
        })
    if "META-INF/jarjar/metadata.json" in names and depth < 3:
        jars = json.loads(zip_file.read("META-INF/jarjar/metadata.json")).get("jars", [])
        for jar in jars:
            child = jar.get("path", "")
            if child in names:
                entry = zip_file.getinfo(child)
                if entry.file_size > 64 * 1024 * 1024:
                    continue
                with zipfile.ZipFile(io.BytesIO(zip_file.read(child))) as nested:
                    info["nested"].append({"path": child, "info": inspect_zip(nested, depth + 1)})
    return info


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source")
    parser.add_argument("engine_scan")
    parser.add_argument("output")
    args = parser.parse_args()
    root = Path(args.source)
    engine = {row["mod"]["File"]: row["mod"] for row in json.loads(Path(args.engine_scan).read_text(encoding="utf-8"))}
    rows = []
    for file in sorted(root.glob("*.jar")):
        try:
            with zipfile.ZipFile(file) as archive:
                info = inspect_zip(archive)
            primary = info["mods"][0] if info["mods"] else None
            row = {
                "file": file.name,
                "filenameMojibakeSuspected": bool(re.search(r"[\ue000-\uf8ff]|鏈烘|娌夋|浼犻", file.name)),
                "reference": info,
                "engine": engine[file.name],
                "differentPrimaryId": bool(primary and primary["id"] != engine[file.name]["Id"]),
            }
        except Exception as exc:
            row = {"file": file.name, "inspectionError": str(exc)}
        rows.append(row)
    Path(args.output).write_text(json.dumps(rows, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({
        "files": len(rows),
        "independentParseErrors": [r for r in rows if "inspectionError" in r],
        "differentPrimaryId": [r["file"] for r in rows if r.get("differentPrimaryId")],
        "suspectedMojibake": sum(r.get("filenameMojibakeSuspected", False) for r in rows),
        "commentedHeadersMissed": sum(r.get("engine", {}).get("Unknown", False) and any(m.get("headerHasComment") for m in r.get("reference", {}).get("mods", [])) for r in rows),
    }, ensure_ascii=False))


if __name__ == "__main__":
    main()

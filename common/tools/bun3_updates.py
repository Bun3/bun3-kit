"""Prepare a Bun3 update in a consumer checkout. Only prepare trusted, stable tags."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import urllib.request

KIT = Path(__file__).resolve().parents[2]
TOOLS = "Bun3.RepositoryTools"
STYLE = Path(".github/style")
PACKAGES = Path("unity/Packages")
VERSION = r"(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)"


def git(*args):
    return subprocess.check_output(["git", "-C", KIT, *args], encoding="utf-8").strip()


def version(value):
    if not re.fullmatch(VERSION, value):
        raise ValueError(f"Expected a stable version, got {value}")
    return tuple(map(int, value.split(".")))


def latest(tags, name):
    prefix = name + "/v"
    values = [tag[len(prefix):] for tag in tags if tag.startswith(prefix)]
    return max((v for v in values if re.fullmatch(VERSION, v)), key=version, default=None)


def newer(candidate, current):
    return bool(candidate and version(candidate) > version(current))


def verify(content, digest):
    if digest != "sha256:" + hashlib.sha256(content).hexdigest():
        raise ValueError("Release asset digest mismatch")


def package_path(name, url):
    if not re.fullmatch(r"com\.bun3\.[a-z0-9.-]+", name):
        return None
    for root in ("unity/Packages", "common/src"):
        path = f"{root}/{name}"
        if url == "https://github.com/Bun3/bun3-kit.git?path=" + path:
            return path
    return None


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def download(url):
    with urllib.request.urlopen(url, timeout=45) as response:
        return response.read()


def tools(tags):
    project = STYLE / "CheckStyle.csproj"
    lock = STYLE / "packages.lock.json"
    current = read(lock)["dependencies"]["net10.0"][TOOLS]["resolved"]
    target = latest(tags, TOOLS)
    if not newer(target, current):
        return []
    tag = f"{TOOLS}/v{target}"
    release = json.loads(download("https://api.github.com/repos/Bun3/bun3-kit/releases/tags/" + tag))
    if release["draft"] or release["prerelease"] or release["tag_name"] != tag:
        raise ValueError("Expected a published stable release")
    filename = f"{TOOLS}.{target}.nupkg"
    asset, = [a for a in release["assets"] if a["name"] == filename]
    content = download(asset["browser_download_url"])
    verify(content, asset["digest"])
    source = project.read_text(encoding="utf-8")
    pin = f'Include="{TOOLS}" Version="[{current}]"'
    if source.count(pin) != 1:
        raise ValueError("Unexpected project version pin")
    folder = STYLE / "packages"
    (folder / filename).write_bytes(content)
    project.write_text(source.replace(pin, pin.replace(current, target)), encoding="utf-8")
    (folder / f"{TOOLS}.{current}.nupkg").unlink()
    subprocess.run(["dotnet", "restore", STYLE, "--force-evaluate", "-p:RestoreLockedMode=false"],
                   check=True)
    result = read(lock)["dependencies"]["net10.0"][TOOLS]
    if result["resolved"] != target:
        raise ValueError("Restore did not select the release")
    return [f"{TOOLS} {current} → {target}"]


def unity(tags):
    manifest = PACKAGES / "manifest.json"
    if not manifest.exists():
        return []
    lock = PACKAGES / "packages-lock.json"
    data = read(lock)
    changes = []
    for name, url in read(manifest)["dependencies"].items():
        path = package_path(name, url)
        if not path:
            continue
        target = latest(tags, name)
        entry = data["dependencies"].get(name)
        if not target or not entry or entry["version"] != url or entry["source"] != "git":
            continue
        old = entry["hash"]
        if not re.fullmatch("[0-9a-f]{40}", old):
            raise ValueError(f"Invalid lock for {name}")
        sha = git("rev-parse", f"refs/tags/{name}/v{target}^{{commit}}")
        if old == sha or git("merge-base", old, sha) != old:
            continue
        current = json.loads(git("show", f"{old}:{path}/package.json"))
        package = json.loads(git("show", f"{sha}:{path}/package.json"))
        if package["name"] != name or package["version"] != target:
            raise ValueError(f"Tag does not match {name} {target}")
        if not newer(target, current["version"]):
            continue
        entry["hash"] = sha
        entry["dependencies"] = package.get("dependencies", {})
        changes.append(f"{name} {current['version']} → {target} ({sha[:10]})")
    if changes:
        lock.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return changes


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("kind", choices=["tools", "unity"])
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    changes = (tools if args.kind == "tools" else unity)(git("tag", "--list").splitlines())
    print("\n".join(changes) or "Already up to date.")
    args.report.write_text("\n".join(changes), encoding="utf-8")

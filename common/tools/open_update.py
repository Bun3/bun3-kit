"""Publish the prepared files via GitHub's signed commit API."""

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
from urllib.parse import urlencode

ALLOWED = {
    "tools": r"\.github/style/(CheckStyle\.csproj|packages\.lock\.json|packages/Bun3\.RepositoryTools\.\d+\.\d+\.\d+\.nupkg)",
    "unity": r"unity/Packages/packages-lock\.json",
}


def api(path, payload=None):
    args = ["gh", "api", path]
    if payload is not None:
        args.extend(["--input", "-"])
    return json.loads(subprocess.check_output(
        args, input=json.dumps(payload).encode() if payload is not None else None))


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8").strip()


def commit(repo, branch, base, title, kind):
    root = ".github/style" if kind == "tools" else "unity/Packages"
    git("add", "-A", "--", root)
    changes = {"additions": [], "deletions": []}
    # GitHub needs a deletion and an addition even when Git detects a rename.
    paths = git("diff", "--cached", "--no-renames", "--name-only").splitlines()
    if not paths or any(not re.fullmatch(ALLOWED[kind], path) for path in paths):
        raise ValueError(f"Unexpected update files: {paths}")
    for path in paths:
        if Path(path).exists():
            content = base64.b64encode(Path(path).read_bytes()).decode()
            changes["additions"].append({"path": path, "contents": content})
        else:
            changes["deletions"].append({"path": path})
    refs = api(f"repos/{repo}/git/matching-refs/heads/{branch}")
    ref = next((r for r in refs if r["ref"] == "refs/heads/" + branch), None)
    if not ref:
        api(f"repos/{repo}/git/refs", {"ref": "refs/heads/" + branch, "sha": base})
    sha = ref["object"]["sha"] if ref else base
    if sha == base:
        result = api("graphql", {
            "query": """mutation($input:CreateCommitOnBranchInput!) {
              createCommitOnBranch(input:$input) { commit { oid } }
            }""",
            "variables": {"input": {
                "branch": {"repositoryNameWithOwner": repo, "branchName": branch},
                "expectedHeadOid": base, "message": {"headline": title},
                "fileChanges": changes,
            }},
        })
        sha = result["data"]["createCommitOnBranch"]["commit"]["oid"]
    remote = api(f"repos/{repo}/git/commits/{sha}")
    if remote["tree"]["sha"] != git("write-tree") or [p["sha"] for p in remote["parents"]] != [base]:
        raise ValueError("Update branch differs from the prepared commit")
    return sha


def publish(kind, report):
    if not report:
        return
    repo = os.environ["GITHUB_REPOSITORY"]
    base = git("rev-parse", "HEAD")
    default = os.environ["BASE_BRANCH"]
    owner = repo.split("/")[0]
    key = hashlib.sha256(report.encode()).hexdigest()[:12]
    branch = f"bun3/{kind}-{key}-{base[:10]}"
    query = urlencode({"head": owner + ":" + branch, "base": default, "state": "all"})
    pulls = api(f"repos/{repo}/pulls?{query}")
    if not pulls:
        opened = api(f"repos/{repo}/pulls?" + urlencode({"base": default, "per_page": 100}))
        for other in opened:
            if other["head"]["label"].startswith(f"{owner}:bun3/{kind}-"):
                print("Review the existing update first:", other["html_url"])
                return
    if pulls and pulls[0]["state"] != "open":
        print("Previously closed. Skipping.")
        return
    title = "⬆️ " + (report if kind == "tools" else "Update Bun3 Unity packages")
    sha = commit(repo, branch, base, title, kind)
    note = ("Auto-merge after the full C# check. Run setup.bat again for installer or hook changes."
            if kind == "tools" else
            "Manual review required. Open Unity, resolve dependencies and commit any lock changes before merging.")
    pr = pulls[0] if pulls else api(f"repos/{repo}/pulls", {
        "head": branch, "base": default, "title": title,
        "body": report.replace("\n", "\n\n") + "\n\n" + note,
    })
    print(pr["html_url"])
    if pr["head"]["sha"] != sha or pr["head"]["repo"]["full_name"] != repo or pr["draft"]:
        raise ValueError("Unexpected pull request head or draft")
    if kind == "tools":
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"sha={sha}\nnumber={pr['number']}", file=output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("kind", choices=list(ALLOWED))
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    publish(args.kind, args.report.read_text(encoding="utf-8"))

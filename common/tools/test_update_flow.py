import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import bun3_updates as updates
import open_update


class FlowTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.addCleanup(os.chdir, Path.cwd())
        os.chdir(tmp.name)

    def test_upgrade_archive_and_restore_lock(self):
        style = updates.STYLE
        folder = style / "packages"
        folder.mkdir(parents=True)
        source = Path("source")
        shutil.copytree(updates.KIT / "common/src/Bun3.RepositoryTools", source)
        spec = source / "Bun3.RepositoryTools.nuspec"
        import xml.etree.ElementTree as xml
        tree = xml.parse(spec)
        for v in ("1.0.0", "1.1.0"):
            tree.find("metadata/version").text = v
            tree.write(spec, encoding="utf-8")
            subprocess.run(["dotnet", "pack", spec, "-o", folder], check=True)
        package = folder / "Bun3.RepositoryTools.1.1.0.nupkg"
        data = package.read_bytes()
        package.unlink()
        asset = {"name": package.name, "browser_download_url": "test",
                 "digest": "sha256:" + hashlib.sha256(data).hexdigest()}
        tag = "Bun3.RepositoryTools/v1.1.0"
        release = {"tag_name": tag, "assets": [asset], "draft": False, "prerelease": False}
        (style / "CheckStyle.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <RestorePackagesPath>$(MSBuildThisFileDirectory)obj/packages</RestorePackagesPath>
            <RestoreSources>$(MSBuildThisFileDirectory)packages</RestoreSources>
            <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Bun3.RepositoryTools" Version="[1.0.0]" PrivateAssets="all" />
          </ItemGroup>
        </Project>""")
        subprocess.run(["dotnet", "restore", style], check=True)
        with patch.object(updates, "download", side_effect=[json.dumps(release), data]):
            self.assertTrue(updates.tools([tag]))
            self.assertEqual(updates.tools([tag]), [])
        self.assertEqual(list(folder.glob("*.nupkg")), [package])
        subprocess.run(["dotnet", "build", style, "--no-restore"], check=True)

    def test_unity_forward_only(self):
        name = "com.bun3.example"
        path = "common/src/" + name
        url = "https://github.com/Bun3/bun3-kit.git?path=" + path
        kit = Path("kit").resolve()
        (kit / path).mkdir(parents=True)
        with patch.object(updates, "KIT", kit):
            updates.git("init", "-q")
            for v in ("1.0.0", "1.1.0"):
                (kit / path / "package.json").write_text(json.dumps({"name": name, "version": v}))
                updates.git("add", path)
                updates.git("-c", "commit.gpgsign=false", "-c", "user.name=test", "-c",
                            "user.email=test@example.com", "commit", "-qm", v)
                updates.git("-c", "tag.gpgSign=false", "tag", name + "/v" + v)
            updates.PACKAGES.mkdir(parents=True)
            lock = updates.PACKAGES / "packages-lock.json"
            entry = {"source": "git", "version": url, "hash": updates.git("rev-parse", "HEAD~1")}
            lock.write_text(json.dumps({"dependencies": {name: entry}}))
            (updates.PACKAGES / "manifest.json").write_text(json.dumps({"dependencies": {name: url}}))
            self.assertTrue(updates.unity([name + "/v1.1.0"]))
            self.assertEqual(updates.read(lock)["dependencies"][name]["hash"], updates.git("rev-parse", "HEAD"))
            self.assertEqual(updates.unity([name + "/v1.0.0"]), [])

    def test_archive_rename_includes_old_package_deletion(self):
        folder = updates.STYLE / "packages"
        folder.mkdir(parents=True)
        old = folder / "Bun3.RepositoryTools.1.0.0.nupkg"
        new = folder / "Bun3.RepositoryTools.1.1.0.nupkg"
        old.write_bytes(b"sample archive")
        git = open_update.git
        git("init", "-q")
        git("config", "diff.renames", "true")
        git("add", old)
        git("-c", "commit.gpgsign=false", "-c", "user.name=test", "-c",
            "user.email=test@example.com", "commit", "-qm", "initial")
        base = git("rev-parse", "HEAD")
        old.rename(new)

        def github(path, payload=None):
            if path == "graphql":
                changes = payload["variables"]["input"]["fileChanges"]
                self.assertEqual(changes["deletions"], [{"path": old.as_posix()}])
                self.assertEqual([a["path"] for a in changes["additions"]], [new.as_posix()])
                return {"data": {"createCommitOnBranch": {"commit": {"oid": "candidate"}}}}
            if path.endswith("/git/commits/candidate"):
                return {"tree": {"sha": git("write-tree")}, "parents": [{"sha": base}]}
            return []

        with patch.object(open_update, "api", side_effect=github):
            self.assertEqual(open_update.commit("test/repo", "update", base, "update", "tools"), "candidate")

    def test_unity_never_emits_merge_outputs(self):
        for kind in ("unity", "tools"):
            output = Path("output-" + kind)
            repo = "test/example"
            pr = {"html_url": "test", "draft": False, "number": 7, "state": "open",
                  "head": {"sha": "abc", "repo": {"full_name": repo}}}
            with patch.dict(os.environ, GITHUB_REPOSITORY=repo, BASE_BRANCH="main", GITHUB_OUTPUT=str(output)), \
                    patch.object(open_update, "git", return_value="base"), \
                    patch.object(open_update, "commit", return_value="abc"), \
                    patch.object(open_update, "api", return_value=[pr]):
                open_update.publish(kind, "upgrade")
            self.assertEqual(output.exists(), kind == "tools")

"""Build the optional Windows x64 diagnostic SDK and the pathing-width Unity spatializer in a new, caller-owned directory."""
import argparse
import hashlib
import shutil
import urllib.request
import os
from pathlib import Path
import subprocess
import sys


def run(*args, cwd=None, env=None):
    subprocess.run(args, cwd=cwd, env=env, check=True)


AUDIO_PLUGIN_INTERFACE_URL = ("https://raw.githubusercontent.com/Unity-Technologies/NativeAudioPlugins/"
                              "bc7893edbba4c8a592777e590e34f21a11d762b4/NativeCode/AudioPluginInterface.h")
AUDIO_PLUGIN_INTERFACE_SHA256 = "d82f1cf073ecd17a727c01761c14fd923277d70497519cc1dea7c179bbeb6197"


def fetch_audio_plugin_interface(destination):
    data = urllib.request.urlopen(AUDIO_PLUGIN_INTERFACE_URL).read()
    if hashlib.sha256(data).hexdigest() != AUDIO_PLUGIN_INTERFACE_SHA256:
        raise RuntimeError("Unexpected AudioPluginInterface.h contents; refusing to build.")
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="New checkout directory (must not exist)")
    parser.add_argument("--cmake", default="cmake")
    parser.add_argument("--generator", default="Visual Studio 17 2022",
                        choices=["Visual Studio 17 2022", "Visual Studio 18 2026"])
    args = parser.parse_args()
    root = args.directory.resolve()
    if root.exists():
        parser.error("The checkout directory must not already exist.")
    env = os.environ.copy()
    env["CMAKE_POLICY_VERSION_MINIMUM"] = "3.15"
    cmake = str(Path(args.cmake).resolve()) if Path(args.cmake).exists() else args.cmake
    if Path(cmake).is_absolute():
        env["PATH"] = str(Path(cmake).parent) + os.pathsep + env.get("PATH", "")
    run("git", "clone", "--branch", "v4.8.1", "--depth", "1",
        "https://github.com/ValveSoftware/steam-audio.git", str(root))
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=root, text=True).strip()
    if revision != "0da18255cca520771f363ee01f100572b39a308e":
        raise RuntimeError("Unexpected upstream revision; refusing to patch.")
    run("git", "apply", str(Path(__file__).with_name("steam-audio-4.8.1-diagnostics.patch")), cwd=root)
    dependencies = root / "core/build/get_dependencies.py"
    dependencies.write_text(dependencies.read_text().replace("Visual Studio 17 2022", args.generator))
    # The shipped binaries must run on x64 CPUs without AVX (Atom/Tremont, Pentium, Celeron).
    manifest = dependencies.with_name("dependencies.json")
    manifest_text = manifest.read_text()
    for flag in ["-DTARGET_C_ARCH=AVX", "-DTARGET_CXX_ARCH=AVX"]:
        if flag not in manifest_text:
            raise RuntimeError("Unexpected PFFFT architecture flags; refusing to build.")
        manifest_text = manifest_text.replace(flag, flag[:-3] + "none")
    manifest.write_text(manifest_text)
    for dependency in ["zlib", "pffft", "mysofa", "flatbuffers"]:
        run(sys.executable, "get_dependencies.py", "--platform", "windows", "--architecture", "x64",
            "--toolchain", "vs2022", "--dependency", dependency, cwd=dependencies.parent, env=env)
    build = root / "core/build-bun3"
    options = ["AVX", "IPP", "MKL", "FFTS", "EMBREE", "RADEONRAYS", "TRUEAUDIONEXT"]
    targets = ["TESTS", "BENCHMARKS", "SAMPLES", "ITESTS", "DOCS"]
    run(cmake, "-S", str(root / "core"), "-B", str(build), "-G", args.generator, "-A", "x64",
        *["-DSTEAMAUDIO_ENABLE_" + name + "=OFF" for name in options],
        *["-DSTEAMAUDIO_BUILD_" + name + "=OFF" for name in targets], env=env)
    run(cmake, "--build", str(build), "--config", "Release", "--target", "phonon", "-j", "8", env=env)

    run("git", "apply", str(Path(__file__).with_name("steam-audio-4.8.1-unity-pathing-width.patch")), cwd=root)
    unity = root / "unity"
    fetch_audio_plugin_interface(unity / "include/unity5/AudioPluginInterface.h")
    (unity / "lib/windows-x64").mkdir(parents=True, exist_ok=True)
    shutil.copy(build / "src/core/Release/phonon.lib", unity / "lib/windows-x64/phonon.lib")
    unity_build = unity / "build-bun3"
    run(cmake, "-S", str(unity), "-B", str(unity_build), "-G", args.generator, "-A", "x64", env=env)
    run(cmake, "--build", str(unity_build), "--config", "Release", "--target", "audioplugin_phonon", "-j", "8", env=env)
    print(build / "src/core/Release/phonon.dll")
    print(unity_build / "src/native/Release/audioplugin_phonon.dll")


if __name__ == "__main__":
    main()

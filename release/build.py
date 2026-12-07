#!/usr/bin/env python3
"""Build the Linux x64 release from the current checkout."""
import argparse
import hashlib
import io
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
MODEL_REVISION = "c28f2883575e590e04d3146ff0713c2448d691ba"
MODEL_HASH = "a1c2b43c44f71e0fa841a4b86700886c199bf87699ea45632c4d831bc6c88957"
VECTOR_HASH = "4d8d434ed3ab16bf6b8f0115441de3794a4858118abb70bec072387d56badfb8"

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def download(url, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    temporary = destination.with_suffix(destination.suffix + ".download")
    try:
        with urllib.request.urlopen(url, timeout=120) as response, temporary.open("wb") as output:
            shutil.copyfileobj(response, output)
        temporary.replace(destination)
    finally:
        temporary.unlink(missing_ok=True)

def checked_asset(path, expected):
    if digest(path) != expected:
        raise ValueError(f"Checksum mismatch for {path}")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True)
    parser.add_argument("--cuda", action="store_true")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?", args.version):
        parser.error("Use a semantic version such as 0.1.0")

    assets = ROOT / "dist/linux-x64/data/embify"
    model = assets / "audio_model.onnx"
    vector = assets / "vector.so"
    if not model.exists():
        download(f"https://huggingface.co/Xenova/clap-htsat-unfused/resolve/{MODEL_REVISION}/onnx/audio_model.onnx", model)
    checked_asset(model, MODEL_HASH)
    if not vector.exists():
        with urllib.request.urlopen("https://github.com/sqliteai/sqlite-vector/releases/download/1.2.0/vector-linux-x86_64-1.2.0.tar.gz", timeout=120) as response:
            archive = response.read()
        with tarfile.open(fileobj=io.BytesIO(archive)) as packed:
            member = next(item for item in packed.getmembers() if item.isfile() and item.name.lstrip("./") == "vector.so")
            with packed.extractfile(member) as stream, vector.open("wb") as output:
                shutil.copyfileobj(stream, output)
    checked_asset(vector, VECTOR_HASH)

    provider = "Microsoft.ML.OnnxRuntime.Gpu.Linux" if args.cuda else "Microsoft.ML.OnnxRuntime"
    name = f"embify-{args.version}-linux-x64" + ("-cuda" if args.cuda else "")
    output = ROOT / "dist/releases"
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="embify-release-") as temporary:
        work = Path(temporary)
        package = work / name
        data = package / "data/embify"
        plugins = package / "plugins"
        notices = package / "notices"
        for folder in (data, plugins, notices):
            folder.mkdir(parents=True)
        # A separate artifacts directory avoids conflicts with Rider builds.
        environment = dict(os.environ, EnableSourceControlManagerQueries="false")
        subprocess.run([
            "dotnet", "build", str(ROOT / "Embify/Embify.csproj"), "-c", "Release",
            f"-p:Version={args.version}", "-p:InstallEmbyOnBuild=false",
            f"-p:EmbyPluginsDir={work / 'no-local-install'}",
            "--artifacts-path", str(work / "plugin-artifacts")
        ], cwd=ROOT, env=environment, check=True)
        plugin = next((work / "plugin-artifacts/bin/Embify").rglob("Embify.dll"))
        shutil.copy2(plugin, plugins / plugin.name)
        subprocess.run([
            "dotnet", "publish", str(ROOT / "Worker/Embify.Worker.csproj"),
            "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
            f"-p:Version={args.version}", f"-p:OrtPackage={provider}",
            "--artifacts-path", str(work / "worker-artifacts"), "-o", str(data / "worker")
        ], cwd=ROOT, env=environment, check=True)
        shutil.copy2(model, data / model.name)
        shutil.copy2(vector, data / vector.name)
        for file in ("install.sh", "README.md", "THIRD_PARTY.md"):
            shutil.copy2(ROOT / "release" / file, package / file)
        shutil.copy2(ROOT / "docs/openapi.json", package / "openapi.json")
        (package / "install.sh").chmod(0o755)
        (data / "worker/Embify.Worker").chmod(0o755)

        sources = {
            "sqlite-vector-LICENSE.txt": "https://raw.githubusercontent.com/sqliteai/sqlite-vector/1.2.0/LICENSE.md",
            "clap-LICENSE.txt": "https://raw.githubusercontent.com/LAION-AI/CLAP/main/LICENSE",
            "mathnet-LICENSE.txt": "https://raw.githubusercontent.com/mathnet/mathnet-numerics/v5.0.0/LICENSE.md",
            "sqlitepclraw-LICENSE.txt": "https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v3.0.5/LICENSE.TXT",
            "efcore-LICENSE.txt": "https://raw.githubusercontent.com/dotnet/efcore/v8.0.22/LICENSE.txt",
            "runtime-LICENSE.txt": "https://raw.githubusercontent.com/dotnet/runtime/v8.0.22/LICENSE.TXT",
            "runtime-THIRD-PARTY-NOTICES.txt": "https://raw.githubusercontent.com/dotnet/runtime/v8.0.22/THIRD-PARTY-NOTICES.TXT",
        }
        nuget = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
        ort = nuget / provider.lower() / "1.23.2"
        for filename in ("LICENSE", "ThirdPartyNotices.txt"):
            shutil.copy2(ort / filename, notices / ("onnxruntime-" + filename + ".txt"))
        shutil.copy2(nuget / "sqlite/3.53.4/LICENSE.txt", notices / "SQLite-LICENSE.txt")
        for filename, url in sources.items():
            download(url, notices / filename)
        archive = output / (name + ".tar.gz")
        with tarfile.open(archive, "w:gz") as packed:
            packed.add(package, arcname=name)
        print(f"Built {archive}", flush=True)
    archives = sorted(output.glob(f"embify-{args.version}-linux-x64*.tar.gz"))
    (output / "SHA256SUMS").write_text("".join(f"{digest(path)}  {path.name}\n" for path in archives))

if __name__ == "__main__":
    main()

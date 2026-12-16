"""Build and validate the local Thunderstore ZIP without publishing."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import tomllib
from zipfile import ZipFile

root = Path(__file__).resolve().parent
metadata = tomllib.loads((root / "thunderstore.toml").read_text(encoding="utf-8"))["package"]
version = metadata["versionNumber"]
subprocess.run(["dotnet", "build", "StayLobby.csproj", "-c", "Release"], cwd=root, check=True)
subprocess.run(["tcli", "build"], cwd=root, check=True)

archive = root / "dist" / f"{metadata['namespace']}-{metadata['name']}-{version}.zip"
plugin_path = "plugins/StayLobby/StayLobby.dll"
dll = root / "bin/Release/netstandard2.1/StayLobby.dll"
required = {"icon.png", "README.md", "manifest.json", "CHANGELOG.md", "LICENSE", "NOTICE.md", plugin_path}


with ZipFile(archive) as package:
    files = [item.filename for item in package.infolist() if not item.is_dir()]
    if package.testzip() or len(files) != len(required) or set(files) != required:
        raise SystemExit("Unexpected files or damaged ZIP")
    manifest = json.loads(package.read("manifest.json"))
    dependencies = [f"{name}-{number}" for name, number in metadata["dependencies"].items()]
    if (manifest["name"], manifest["version_number"], manifest["dependencies"]) != (metadata["name"], version, dependencies):
        raise SystemExit("Manifest metadata mismatch")
    for name in ("README.md", "CHANGELOG.md", "NOTICE.md"):
        package.read(name).decode("utf-8")
    icon = package.read("icon.png")
    if not icon.startswith(b"\x89PNG\r\n\x1a\n") or struct.unpack(">II", icon[16:24]) != (256, 256):
        raise SystemExit("Icon must be a 256x256 PNG")
    if package.read(plugin_path) != dll.read_bytes():
        raise SystemExit("Plugin in ZIP does not match the Release DLL")

print(f"{archive.name} SHA-256: {hashlib.sha256(archive.read_bytes()).hexdigest()}")

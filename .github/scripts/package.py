import plistlib
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

rid = sys.argv[1]
published = Path("publish-output")
assets = Path("release-assets")
assets.mkdir(exist_ok=True)
app_name = "TelegramInstantArchive"

with tempfile.TemporaryDirectory() as temporary:
    staging = Path(temporary)
    if rid.startswith("osx-"):
        bundle = staging / "Telegram Archive.app" / "Contents"
        executable_dir = bundle / "MacOS"
        resources = bundle / "Resources"
        shutil.copytree(published, executable_dir)
        resources.mkdir(parents=True)
        (executable_dir / app_name).chmod(0o755)
        with (bundle / "Info.plist").open("wb") as stream:
            plistlib.dump({
                "CFBundleName": "Telegram Archive",
                "CFBundleDisplayName": "Telegram Archive",
                "CFBundleIdentifier": "org.telegramarchive.desktop",
                "CFBundleExecutable": app_name,
                "CFBundlePackageType": "APPL",
                "CFBundleShortVersionString": "1.0",
                "CFBundleVersion": "1",
                "CFBundleIconFile": "archive.icns",
                "NSHighResolutionCapable": True,
            }, stream)
        iconset = staging / "archive.iconset"
        iconset.mkdir()
        source = Path("src/TelegramInstantArchive/Assets/telegram-archiver.png")
        for size in (16, 32, 128, 256, 512):
            for scale in (1, 2):
                suffix = "@2x" if scale == 2 else ""
                output = iconset / f"icon_{size}x{size}{suffix}.png"
                subprocess.run(["sips", "-z", str(size * scale), str(size * scale),
                                str(source), "--out", str(output)], check=True,
                               stdout=subprocess.DEVNULL)
        subprocess.run(["iconutil", "-c", "icns", str(iconset),
                        "-o", str(resources / "archive.icns")], check=True)
        package_root = staging / "Telegram Archive.app"
    else:
        package_root = staging / f"TelegramArchive-{rid}"
        shutil.copytree(published, package_root)
        if rid.startswith("linux-"):
            (package_root / app_name).chmod(0o755)
        if rid == "win-x64":
            shutil.copy2(published / f"{app_name}.exe", assets / f"{app_name}-win-x64.exe")

    with zipfile.ZipFile(assets / f"TelegramArchive-{rid}.zip", "w",
                         compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for file in sorted(package_root.rglob("*")):
            if file.is_file():
                archive.write(file, file.relative_to(staging))

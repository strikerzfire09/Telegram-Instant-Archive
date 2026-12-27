import os
import subprocess
from pathlib import Path


def git(*args):
    return subprocess.check_output(["git", *args], text=True, stderr=subprocess.DEVNULL).strip()


try:
    previous = git("describe", "--tags", "--match", "build-*", "--abbrev=0", "HEAD^")
except subprocess.CalledProcessError:
    previous = None

revision = f"{previous}..HEAD" if previous else "HEAD"
log = git("log", "--no-merges", "--format=%h %s", "-n", "100", revision)
commits = log.splitlines() if log else []
try:
    changed = git("diff", "--name-only", previous, "HEAD") if previous else git(
        "ls-tree", "-r", "--name-only", "HEAD")
except subprocess.CalledProcessError:
    changed = ""

paths = changed.splitlines()
areas = []
for label, prefix in (
    ("Application", "src/"),
    ("Tests", "tests/"),
    ("Build automation", ".github/"),
):
    count = sum(path.startswith(prefix) for path in paths)
    if count:
        areas.append(f"- {label} — {count} file(s) changed")
other = sum(not path.startswith(("src/", "tests/", ".github/")) for path in paths)
if other:
    areas.append(f"- Other project files — {other} file(s) changed")

notes = [
    "## Changes",
    "",
    *[f"- {commit[8:]} (`{commit[:7]}`)" for commit in commits],
    *([] if commits else ["- No new commit messages."]),
    "",
    "## Affected areas",
    "",
    *(areas or ["- No file changes detected."]),
    "",
    "## Downloads",
    "",
    "- Windows x64 — standalone EXE or ZIP",
    "- Linux x64 — ZIP",
    "- macOS Apple Silicon and Intel — ZIP containing the app bundle",
    "",
]
body = "\n".join(notes)
Path("release-notes.md").write_text(body, encoding="utf-8")
if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
    with open(summary, "a", encoding="utf-8") as stream:
        stream.write(body)

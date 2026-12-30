#!/usr/bin/env python3
"""Check the committed website. Only --publish uploads the current private main."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
REMOTE = "https://github.com/denis-petruk/MuscleCutiesDev.git"
SITE = "services/static/"
REQUIRED = {
    ".well-known/apple-app-site-association", "_headers", "404.html", "index.html",
    "privacy.html", "terms.html", "health.html", "support.html", "robots.txt",
    "sitemap.xml", "site.css", "home.css", "site.js", "home.js", "lang-init.js",
}
ASSET = re.compile(
    r"assets/(?:(?:food|map|moves)/)?[a-zA-Z0-9_-]+\.(?:svg|webp|mp4|png|jpg|ttf|woff2)"
    r"|assets/OFL(?:-Literata)?\.txt"
)


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=ROOT)


def manifest(commit):
    files = {}
    for entry in git("ls-tree", "-rz", commit, "--", SITE).decode().split("\0"):
        if not entry:
            continue
        info, path = entry.split("\t", 1)
        mode, kind, oid = info.split()
        name = path.removeprefix(SITE)
        if (not path.startswith(SITE) or mode != "100644" or kind != "blob"
                or (name not in REQUIRED and not ASSET.fullmatch(name))):
            raise SystemExit(f"Rejected website entry: {path!r}")
        files[name] = oid
    missing = REQUIRED - files.keys()
    if missing:
        raise SystemExit(f"Missing website files: {sorted(missing)}")
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--publish", action="store_true", help="Upload to musclecuties.app")
    args = parser.parse_args()
    commit = git("rev-parse", "HEAD").decode().strip()
    files = manifest(commit)
    print(f"Checked {len(files)} files in {SITE} at {commit}", flush=True)
    if not args.publish:
        return

    # Read immutable blobs, never local paths, an archive supplied by the caller or a worktree.
    with tempfile.TemporaryDirectory() as temp:
        site = Path(temp).resolve() / "site"
        for name, oid in files.items():
            target = site / name
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as out:
                subprocess.run(["git", "--no-replace-objects", "cat-file", "blob", oid], cwd=ROOT, stdout=out, check=True)

        if git("ls-remote", "--exit-code", REMOTE, "refs/heads/main").split()[0].decode() != commit:
            raise SystemExit("Publication requires the current MuscleCutiesDev main commit.")
        subprocess.run([
            "npx", "--yes", "wrangler@4.177.0", "pages", "deploy", str(site),
            "--project-name", "musclecuties-legal", "--branch", "main", "--commit-hash", commit,
        ], cwd=site.parent, check=True)


if __name__ == "__main__":
    main()

"""Exercise the publish boundary without contacting Cloudflare or GitHub."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = Path("tools/deployment/deploy_site.py")


class SiteDeploymentTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.repo = Path(temp.name)
        (self.repo / SCRIPT.parent).mkdir(parents=True)
        shutil.copy(ROOT / SCRIPT, self.repo / SCRIPT)
        self.site = self.repo / "services/static"
        for name in (
            "index.html", "404.html", "health.html", "privacy.html", "terms.html", "support.html",
            "_headers", ".well-known/apple-app-site-association", "robots.txt", "sitemap.xml",
            "site.css", "home.css", "site.js", "home.js", "lang-init.js", "assets/icon.png",
        ):
            path = self.site / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("public")
        (self.repo / "MuscleCuties.sln").write_text("private")
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.name", "Test")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", f"url.{self.repo}.insteadOf", "https://github.com/denis-petruk/MuscleCutiesDev.git")
        self.commit()
        fake = self.repo / "npx"
        fake.write_text("""#!/usr/bin/env python3
import sys
from pathlib import Path
out = Path(__file__).with_name("upload")
out.touch()
args = sys.argv[1:]
folder = Path(args[args.index("deploy") + 1])
assert folder.is_absolute() and folder.parent == Path.cwd()
assert args[args.index("--project-name") + 1] == "musclecuties-legal"
assert args[args.index("--branch") + 1] == "main"
out.write_text("\\n".join(sorted(str(p.relative_to(folder)) for p in folder.rglob("*") if p.is_file())))
""")
        fake.chmod(0o700)
        self.upload = self.repo / "upload"

    def git(self, *args):
        subprocess.run(["git", *args], cwd=self.repo, check=True, capture_output=True)

    def commit(self):
        self.git("add", "services/static", "MuscleCuties.sln", str(SCRIPT))
        self.git("commit", "-qm", "Fixture")

    def run_site(self, *args):
        return subprocess.run(["python3", self.repo / SCRIPT, *args], cwd=self.repo.parent,
                              env={**os.environ, "PATH": f"{self.repo}:{os.environ['PATH']}"},
                              capture_output=True, text=True)

    def rejected(self, *args):
        result = self.run_site("--publish", *args)
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(self.upload.exists())

    def test_default_checks_without_publishing(self):
        result = self.run_site()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(self.upload.exists())

    def test_only_committed_site_reaches_uploader(self):
        expected = sorted(str(p.relative_to(self.site)) for p in self.site.rglob("*") if p.is_file())
        (self.site / "assets/local.png").write_text("untracked")
        result = self.run_site("--publish")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.upload.read_text().splitlines(), expected)

    def test_directory_override_is_rejected(self):
        self.rejected(str(self.repo))

    def test_unmerged_commit_is_rejected(self):
        self.git("switch", "-qc", "topic")
        (self.site / "index.html").write_text("unmerged")
        self.commit()
        self.rejected()

    def test_missing_headers_are_rejected(self):
        (self.site / "_headers").unlink()
        self.commit()
        self.rejected()

    def test_link_to_private_file_is_rejected(self):
        (self.site / "assets/link.png").symlink_to("../../../MuscleCuties.sln")
        self.commit()
        self.rejected()

    def test_unexpected_files_are_rejected(self):
        for name in ("src/server.cs", "assets/.env", "_worker.js", "assets/backup.zip"):
            with self.subTest(name=name):
                path = self.site / name
                path.parent.mkdir(exist_ok=True)
                path.write_text("unexpected")
                self.commit()
                self.rejected()
                path.unlink()

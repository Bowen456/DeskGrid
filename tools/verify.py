"""Run the DeskGrid test gate. Publishing is opt-in per checkout."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
BUILD = ROOT / ".build"
PIN = "0f8f73ee54eeeb8d323729e627d461e1d4c7e0ad"
REPO = "Bowen456/DeskGrid"
URL = f"https://github.com/{REPO}.git"
FILES = """
.gitattributes .gitignore AGENTS.md README.md assets/DeskGrid.ico
build.ps1 test.ps1 upstream.patch tools/verify.py tests/PreviewTests.cs
third_party/PecoFence/LICENSE third_party/PecoFence/NOTICE
src/ArchiveEngine.cs src/ArchiveStyle.cs src/ArchiveWindow.cs
src/FolderPicker.cs src/QuickPreview.cs
""".split()


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def git(*args, cwd=ROOT, env=None):
    return subprocess.check_output(["git", *args], cwd=cwd, env=env).decode("utf8").strip()


def check_source(source, tmp):
    require(git("rev-parse", "HEAD", cwd=source) == PIN, "Unexpected upstream revision")
    icon = "crates/app/assets/pecofence.ico"
    require((source / icon).read_bytes() == (ROOT / "assets/DeskGrid.ico").read_bytes(),
            "Copy assets/DeskGrid.ico into the upstream build first")
    # Reconstruct the expected tree without touching the developer's index.
    env = dict(os.environ, GIT_INDEX_FILE=str(tmp / "index"))
    def index(*args):
        return git(*args, cwd=source, env=env)
    index("read-tree", PIN)
    index("apply", "--cached", str(ROOT / "upstream.patch"))
    changes = index("diff", "--no-ext-diff", "--name-only", "--", ".", ":(exclude)" + icon)
    extra = index("ls-files", "--others", "--exclude-standard")
    require(not (changes or extra), f"Update upstream.patch before testing:\n{changes}\n{extra}")


def fixtures(folder):
    (folder / "text.txt").write_text("快速预览\n第二行", encoding="utf8")
    (folder / "中文.txt").write_text("中文", encoding="gbk")
    (folder / "unknown.fake").write_bytes(b"123")
    (folder / "invalid.pdf").write_bytes(b"123")
    for ext, files in {
        "docx": {"word/document.xml": "<document><p><r><t>采购明细</t></r></p></document>"},
        "xlsx": {"xl/sharedStrings.xml": "<sst><si><t>库存</t></si></sst>",
                 "xl/worksheets/sheet1.xml": '<sheet><row><c t="s"><v>0</v></c><c><v>123</v></c></row></sheet>'},
        "pptx": {"ppt/slides/slide1.xml": "<s><p><t>月报</t></p></s>"},
        "zip": {"a.txt": "txt", "b.txt": "txt"}
    }.items():
        with ZipFile(folder / ("sample." + ext), "w") as archive:
            for name, contents in files.items():
                archive.writestr(name, contents)

    pdf = b"%PDF-1.4\n"
    offsets = []
    objects = ["<< /Type /Catalog /Pages 2 0 R >>",
               "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"] + [
               "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 500] /Resources << >> >>"] * 2
    for n, body in enumerate(objects, 1):
        offsets.append(len(pdf))
        pdf += f"{n} 0 obj\n{body}\nendobj\n".encode()
    start = len(pdf)
    pdf += b"xref\n0 5\n0000000000 65535 f \n"
    pdf += b"".join(f"{v:010d} 00000 n \n".encode() for v in offsets)
    pdf += f"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n".encode()
    (folder / "sample.pdf").write_bytes(pdf)


def preview_tests(tmp):
    win = Path(os.environ["WINDIR"])
    meta = win / "System32/WinMetadata"
    runtime = next((win / "Microsoft.NET/assembly/GAC_MSIL/System.Runtime").rglob("System.Runtime.dll"))
    compiler = win / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    refs = ["System.Runtime.Serialization.dll", "System.Windows.Forms.dll", "System.Drawing.dll",
            "System.IO.Compression.dll", "System.Xml.Linq.dll", "System.Runtime.WindowsRuntime.dll",
            runtime, meta / "Windows.Foundation.winmd", meta / "Windows.Data.winmd", meta / "Windows.Storage.winmd"]
    exe = tmp / "PreviewTests.exe"
    subprocess.run([compiler, "/nologo", "/utf8output", "/codepage:65001", "/target:exe",
                    "/platform:x64", "/optimize+", "/main:Tests", f"/out:{exe}",
                    *[f"/reference:{ref}" for ref in refs],
                    *[ROOT / name for name in FILES if name.endswith(".cs")]], cwd=ROOT, check=True)
    folder = tmp / "fixtures"
    folder.mkdir()
    fixtures(folder)
    subprocess.run([exe], cwd=folder, check=True)


def snapshot():
    return {f: hashlib.sha256((ROOT / f).read_bytes()).digest() for f in FILES}


def preflight():
    require(git("branch", "--show-current") == "main", "Automatic sync only runs on main")
    for option in ([], ["--push"]):
        require(git("remote", "get-url", *option, "--all", "origin") == URL, "Unexpected origin")
    require(not git("diff", "--cached", "--name-only"), "Resolve staged changes before automatic sync")
    other = set(git("ls-files", "--cached", "--others", "--exclude-standard").splitlines()) - set(FILES)
    require(not other, f"Review files outside the DeskGrid sync list: {sorted(other)}")
    return git("rev-parse", "HEAD")


def publish(head, tested, message):
    gh = shutil.which("gh") or BUILD / "gh.exe"
    os.environ.update(GH_PROMPT_DISABLED="1", GH_NO_UPDATE_NOTIFIER="1", GIT_TERMINAL_PROMPT="0")
    def api(endpoint):
        return json.loads(subprocess.check_output([gh, "api", "--hostname", "github.com", endpoint], cwd=ROOT))
    require(api("user")["login"] == "Bowen456", "Unexpected GitHub account")
    repo = api("repos/" + REPO)
    require(repo["private"] is False and repo["visibility"] == "public"
            and repo["full_name"] == REPO and repo["id"] == 1506767928,
            "Destination is not the expected public repository")
    require(preflight() == head and snapshot() == tested, "Files or HEAD changed during tests. Run again.")
    git("add", "--", *FILES)
    require(snapshot() == tested and not git("diff", "--name-only"), "Source changed during staging")
    if git("diff", "--cached", "--name-only"):
        git("commit", "-m", message)
    commit = git("rev-parse", "HEAD")
    # An earlier offline run may have committed successfully but failed to push.
    git("-c", "push.followTags=false", "push", "-u", "origin", commit + ":refs/heads/main")
    require(git("ls-remote", "origin", "refs/heads/main").split()[0] == commit, "Remote verification failed")
    print(f"Verified public sync: {REPO} main {commit}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("--no-sync", action="store_true")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--message", default="同步通过测试的桌面格改动")
    args = parser.parse_args()
    source = args.source.resolve()
    enabled = not args.no_sync and git("config", "--local", "--bool", "--default=false", "deskgrid.autosync") == "true"
    if enabled:
        head = preflight()
    tested = snapshot()
    BUILD.mkdir(exist_ok=True)
    with TemporaryDirectory(dir=BUILD) as work:
        tmp = Path(work)
        check_source(source, tmp)
        preview_tests(tmp)
        cargo = ["cargo", "test", "--locked", "--no-fail-fast", "-p", "pecofence", "-p", "pecofence-core"]
        if args.offline:
            cargo.append("--offline")
        subprocess.run(cargo, cwd=source, check=True)
        check_source(source, tmp)
    if enabled:
        publish(head, tested, args.message)
    else:
        print("Tests passed. GitHub sync disabled.")


if __name__ == "__main__":
    main()

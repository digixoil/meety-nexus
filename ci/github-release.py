#!/usr/bin/env python3
"""Creates or updates the GitHub release of a tag, with its section of CHANGELOG.md as notes.

The changelog is the only copy of the notes: edit it, never the release on GitHub, which this
script overwrites. Safe to run again (an existing release is updated) and for older tags (only
the highest released version in the changelog is marked "latest").

Usage: ci/github-release.py [--dry-run] [--asset FILE]... [--asset-dir DIR] <git-tag>...
       for example v0.3.1, or several tags. Each --asset, and each file in --asset-dir, is attached
       to every named release; an asset of the same name is replaced.
Environment: GITHUB_TOKEN (fine-grained token for the repository, "Contents: read and write"),
GITHUB_REPOSITORY (default russlank/meety-nexus), DOCKERHUB_REPOSITORY (default russlank/meety-nexus).
Only the Python standard library; no third-party packages.
"""

import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

API = os.environ.get("GITHUB_API_URL", "https://api.github.com")
UPLOADS = os.environ.get("GITHUB_UPLOADS_URL", "https://uploads.github.com")
CHANGELOG = Path(__file__).resolve().parent.parent / "CHANGELOG.md"
HEADING = re.compile(r"^## \[(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\]", re.MULTILINE)


def version_key(version: str) -> tuple[int, ...]:
    return tuple(int(part) for part in version.split("-")[0].split("."))


def docker_hub_digest(image: str, version: str) -> str | None:
    """The digest of this version on Docker Hub, None if it is not there."""
    url = f"https://hub.docker.com/v2/repositories/{image}/tags/{version}"
    request = urllib.request.Request(url, headers={"User-Agent": "meety-nexus-release-script"})
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)["digest"]
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        sys.exit(f"GET {url}: HTTP {error.code}")


def notes_for(
    version: str, tag: str, text: str, repository: str, image: str, digest: str | None
) -> str:
    """The version's changelog section, with links that work outside the repository."""
    headings = list(HEADING.finditer(text))
    start = next((h for h in headings if h.group(1) == version), None)
    if start is None and "-" in version:
        return f"Pre-release for testing. Planned changes: [changelog](https://github.com/{repository}/blob/{tag}/CHANGELOG.md).\n"
    if start is None:
        sys.exit(f"{CHANGELOG.name} has no section for {version}")
    following = [h.start() for h in headings if h.start() > start.start()]
    end = min(following) if following else text.find("\n[Unreleased]:")
    body = text[start.end() : end if end > 0 else len(text)]
    body = body.split("\n", 1)[1] if "\n" in body else ""  # the rest of the heading line (date)
    # Reference definitions (the compare links) belong to the file, not to one section.
    body = re.sub(r"^\[[^\]]+\]: \S+\s*$", "", body, flags=re.MULTILINE).strip()
    # Relative links point at the files as they were at this tag.
    body = re.sub(
        r"\]\((?!https?://|#)([^)]+)\)",
        lambda m: f"](https://github.com/{repository}/blob/{tag}/{m.group(1)})",
        body,
    )
    compare = re.search(rf"^\[{re.escape(version)}\]: (\S+)$", text, re.MULTILINE)
    pull = (
        f"Image: `docker pull {image}:{version}` ([Docker Hub](https://hub.docker.com/r/{image}/tags)), "
        f"digest `{digest}`. "
        if digest
        else ""
    )
    footer = [
        "",
        "---",
        "",
        pull + f"Install and upgrade: [deployment guide](https://github.com/{repository}/blob/{tag}/doc/deployment.md).",
    ]
    if compare:
        footer.append(f"Changes: {compare.group(1)}")
    return body + "\n" + "\n".join(footer) + "\n"


def call(
    method: str, url: str, token: str, body: dict | None = None, raw: bytes | None = None
) -> tuple[int, dict]:
    headers = {
        "Accept": "application/vnd.github+json",
        "Authorization": f"Bearer {token}",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "meety-nexus-release-script",
    }
    data = None
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    elif raw is not None:
        headers["Content-Type"] = "application/octet-stream"
        data = raw
    request = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return response.status, json.loads(response.read() or b"{}")
    except urllib.error.HTTPError as error:
        if error.code == 404 and method == "GET":
            return 404, {}
        # The answer names the problem (scope, validation); it never contains the token.
        detail = error.read().decode(errors="replace")[:300]
        sys.exit(f"{method} {url}: HTTP {error.code} {detail}")


def attach(release: dict, assets: list[Path], repository: str, token: str) -> None:
    """Uploads the files to the release; one of the same name is deleted first."""
    existing = {asset["name"]: asset["id"] for asset in release.get("assets", [])}
    for path in assets:
        if path.name in existing:
            call("DELETE", f"{API}/repos/{repository}/releases/assets/{existing[path.name]}", token)
        query = urllib.parse.urlencode({"name": path.name})
        url = f"{UPLOADS}/repos/{repository}/releases/{release['id']}/assets?{query}"
        call("POST", url, token, raw=path.read_bytes())
        print(f"  asset {path.name}")


def main() -> None:
    args = sys.argv[1:]
    dry_run = "--dry-run" in args
    assets: list[Path] = []
    tags: list[str] = []
    rest = iter(args)
    for arg in rest:
        if arg == "--asset":
            path = Path(next(rest, ""))
            if not path.is_file():
                sys.exit(f"--asset {path}: no such file")
            assets.append(path)
        elif arg == "--asset-dir":
            folder = Path(next(rest, ""))
            if not folder.is_dir():
                sys.exit(f"--asset-dir {folder}: no such folder")
            found = sorted(path for path in folder.iterdir() if path.is_file())
            if not found:
                sys.exit(f"--asset-dir {folder}: no files")
            assets.extend(found)
        elif not arg.startswith("--"):
            tags.append(arg)
    if not tags:
        sys.exit(__doc__)
    repository = os.environ.get("GITHUB_REPOSITORY", "russlank/meety-nexus")
    image = os.environ.get("DOCKERHUB_REPOSITORY", "russlank/meety-nexus")
    text = CHANGELOG.read_text(encoding="utf-8")
    released = [h.group(1) for h in HEADING.finditer(text) if "-" not in h.group(1)]
    newest = max(released, key=version_key) if released else None
    token = os.environ.get("GITHUB_TOKEN", "")
    if not dry_run and not token:
        sys.exit("GITHUB_TOKEN is required")

    for tag in tags:
        if not re.fullmatch(r"v\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?", tag):
            sys.exit(f"{tag}: not a release tag (vX.Y.Z)")
        version = tag[1:]
        prerelease = "-" in version
        release = {
            "tag_name": tag,
            "name": f"Meety Nexus {version}",
            "body": notes_for(
                version, tag, text, repository, image, docker_hub_digest(image, version)
            ),
            "prerelease": prerelease,
            "make_latest": "true" if version == newest else "false",
        }
        if dry_run:
            print(f"== {release['name']} (prerelease: {prerelease}, latest: {release['make_latest']})")
            print(release["body"])
            for path in assets:
                print(f"  asset {path.name} ({path.stat().st_size} bytes)")
            continue
        status, existing = call("GET", f"{API}/repos/{repository}/releases/tags/{tag}", token)
        if status == 404:
            _, saved = call("POST", f"{API}/repos/{repository}/releases", token, release)
            print(f"{tag}: release created")
        else:
            del release["tag_name"]
            _, saved = call(
                "PATCH", f"{API}/repos/{repository}/releases/{existing['id']}", token, release
            )
            print(f"{tag}: release updated")
        attach(saved, assets, repository, token)


if __name__ == "__main__":
    main()

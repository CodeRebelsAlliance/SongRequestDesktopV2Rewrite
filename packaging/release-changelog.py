#!/usr/bin/env python3
"""Extract one version's section from CHANGELOG.md for a GitHub release.

Usage:
    python3 packaging/release-changelog.py --version 7.0.0
    python3 packaging/release-changelog.py --verify

The release workflow uses the first form as the release body. `--verify` checks
that Directory.Build.props has a matching, non-empty changelog section.
"""

from __future__ import annotations

import argparse
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CHANGELOG = ROOT / "CHANGELOG.md"
BUILD_PROPS = ROOT / "Directory.Build.props"

HEADING = re.compile(
    r"^##\s+\[?v?([0-9]+(?:\.[0-9]+)*)\]?(?:\s*[-–—]\s*(.*?))?\s*$"
)
ANY_H2 = re.compile(r"^##\s+")


def read_version_from_props() -> str:
    match = re.search(
        r"<Version>\s*([^<\s]+)\s*</Version>",
        BUILD_PROPS.read_text(encoding="utf-8-sig"),
    )
    if not match:
        raise SystemExit("Could not read <Version> from Directory.Build.props")
    return match.group(1)


def section_for(version: str) -> str:
    if not CHANGELOG.exists():
        raise SystemExit("CHANGELOG.md is missing")

    wanted = version.strip().lstrip("vV")
    lines = CHANGELOG.read_text(encoding="utf-8-sig").splitlines()
    start = None
    end = len(lines)

    for index, line in enumerate(lines):
        match = HEADING.match(line)
        if not match:
            continue
        found = match.group(1)
        if start is None:
            if found == wanted:
                start = index
            continue
        if ANY_H2.match(line):
            end = index
            break

    if start is None:
        raise SystemExit(
            f"No changelog section for version {wanted}. "
            "Add a '## {wanted} - YYYY-MM-DD' entry to CHANGELOG.md.".format(wanted=wanted)
        )

    section = "\n".join(lines[start:end]).strip()
    if not section:
        raise SystemExit(f"Changelog section for {wanted} is empty.")
    if not re.search(r"(?m)^###\s+\S", section):
        raise SystemExit(
            f"Changelog section for {wanted} has no '### Added/Changed/Fixed' subsections."
        )
    return section + "\n"


def main() -> int:
    # The release job runs on Windows. Its console encoding is cp1252, which
    # cannot represent the arrows/quotes/dashes used in the changelog, so force
    # UTF-8 on stdout (redirected to the GitHub output file).
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", help="version to extract, e.g. 7.0.0 or v7.0.0")
    parser.add_argument(
        "--verify",
        action="store_true",
        help="verify the current Directory.Build.props version has a valid section",
    )
    args = parser.parse_args()

    version = args.version
    if args.verify or not version:
        version = read_version_from_props()

    sys.stdout.write(section_for(version))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

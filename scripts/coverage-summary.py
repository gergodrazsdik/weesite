#!/usr/bin/env python3
"""Lines and branches covered by area, merged from the suites' Cobertura reports (T-0218).

`just coverage` runs every suite and prints this. An area is a project, and for Weesite.Web each
of its top folders (Admin, Agents, Analytics...), its top-level files together.

A line counts once, however many suites and classes list it (lambdas, partial classes): covered
if any of them ran it. Branches can't be merged exactly from Cobertura, which says how many of a
line's branches a suite took but not which: a line gets the most any one suite took, so the
branch figures are a lower bound. (The coverage extension's own merge, `merge-coverage`, loses
about a fifth of the branches, and its binary `.coverage` format has none: neither helps.)

The browser scripts are an area of their own, JavaScript, from V8's coverage (`--js`): what
Chromium ran in the browser tests (tests/Weesite.Web.EndToEnd/ScriptCoverage.cs) and what Node ran
in the unit tests (`NODE_V8_COVERAGE`), both in V8's format. Lines only: see `js_lines`.

Standard library only:

    scripts/coverage-summary.py [--js-root <wwwroot> --js <dir>...] <report.cobertura.xml>...
"""

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path, PurePath
from urllib.parse import unquote, urlparse

# The project whose top folders are areas of their own.
SPLIT = "Weesite.Web"
TOP_LEVEL = "(top-level files)"
BRANCHES = "condition-coverage"


def area(package: str, filename: str) -> str:
    """The area a file belongs to: its project, or for SPLIT the project's top folder."""
    if package != SPLIT:
        return package
    parts = PurePath(filename.replace("\\", "/")).parts
    for i in range(len(parts) - 1):
        if parts[i : i + 2] == ("src", package):
            below = parts[i + 2 :]
            return (
                f"{package}/{below[0]}" if len(below) > 1 else f"{package}/{TOP_LEVEL}"
            )
    # Not below src/ (generated code, if the settings let some in): an area of its own.
    return f"{package}/(elsewhere)"


def branches(line: ET.Element) -> tuple[int, int]:
    """Branches taken and branches in all, from `condition-coverage="50% (1/2)"`."""
    value = line.get(BRANCHES)
    if not value or "(" not in value:
        return 0, 0
    taken, total = value[value.index("(") + 1 : value.index(")")].split("/")
    return int(taken), int(total)


def read(
    paths: list[str],
) -> dict[str, dict[tuple[str, int], tuple[bool, int, int]]]:
    """Per area, each (file, line): covered, branches taken, branches in all."""
    areas: dict[str, dict[tuple[str, int], tuple[bool, int, int]]] = defaultdict(dict)
    packages = (p for path in paths for p in ET.parse(path).getroot().iter("package"))
    for package in packages:
        name = package.get("name", "")
        for cls in package.iter("class"):
            filename = cls.get("filename", "")
            lines = areas[area(name, filename)]
            for line in cls.findall("./lines/line"):
                key = (filename, int(line.get("number", "0")))
                hit = int(line.get("hits", "0")) > 0
                taken, total = branches(line)
                was = lines.get(key, (False, 0, 0))
                lines[key] = (was[0] or hit, max(was[1], taken), max(was[2], total))
    return areas


def row(label: str, lines: list[tuple[bool, int, int]]) -> str:
    covered = sum(1 for hit, _, _ in lines if hit)
    taken = sum(t for _, t, _ in lines)
    total = sum(n for _, _, n in lines)

    def rate(part: int, whole: int) -> str:
        return (
            f"{100 * part / whole:5.1f} % {part:>6}/{whole:<6}"
            if whole
            else f"{'-':>7} {'':>13}"
        )

    return f"{label:<36} {rate(covered, len(lines))}  {rate(taken, total)}"


# The JavaScript area: the scripts in wwwroot/ but the vendored packages, by folder.
JS = "JavaScript"
JS_SKIP = ("lib",)
JS_LOWEST = 5
# A fingerprinted address, name.<hash>.js, as MapStaticAssets serves the scripts.
FINGERPRINT = re.compile(r"^(?P<name>.+)\.[0-9a-z]+\.js$")


class Script:
    """One script in wwwroot/: its code lines in UTF-16 code units, as V8 counts, and what ran."""

    def __init__(self, path: Path) -> None:
        text = path.read_text(encoding="utf-8")
        # Code lines, as (start, end) units from the line's first to its last non-blank
        # character. Lines that are blank or only a comment (starting //, /*, * or */) don't
        # count: a rough cut, without a JavaScript parser, that fits these scripts.
        self.lines: list[tuple[int, int]] = []
        unit = 0
        for line in text.splitlines(keepends=True):
            units = [1 + (ord(c) > 0xFFFF) for c in line]
            stripped = line.strip()
            if stripped and not stripped.startswith(("//", "/*", "*")):
                lead = len(line) - len(line.lstrip())
                tail = len(line.rstrip())
                start = unit + sum(units[:lead])
                self.lines.append((start, start + sum(units[lead:tail])))
            unit += sum(units)
        self.size = unit
        self.ran = 0  # A bit per unit: 1 when it ran in some entry.
        # Functions that ran but came without block ranges: all their lines count as covered,
        # untaken branches too (F-0307).
        self.without_blocks = 0

    def add(self, functions: list[dict]) -> bool:
        """Adds one V8 entry for the script; False when its offsets don't fit the file."""
        ranges = [r for f in functions for r in f.get("ranges", [])]
        self.without_blocks += sum(
            1
            for f in functions
            if not f.get("isBlockCoverage", True)
            and f.get("ranges")
            and f["ranges"][0]["count"]
        )
        if any(r["endOffset"] > self.size for r in ranges) or any(
            r["startOffset"] == 0 and r["endOffset"] != self.size for r in ranges
        ):
            return False
        # A unit ran when the innermost range around it has a count. V8's ranges nest
        # (functions in functions, blocks in functions) or don't touch, so sorted by start,
        # outer first, each is written over the ones around it.
        ran = bytearray(self.size)
        for r in sorted(ranges, key=lambda r: (r["startOffset"], -r["endOffset"])):
            start, end = r["startOffset"], r["endOffset"]
            ran[start:end] = (b"\x01" if r["count"] else b"\x00") * (end - start)
        self.ran |= int.from_bytes(ran, "little")
        return True

    def covered(self) -> list[bool]:
        ran = self.ran.to_bytes(self.size, "little")
        return [any(ran[a:b]) for a, b in self.lines]


def js_file(root: Path, url: str) -> str | None:
    """The script in wwwroot/ an entry's URL names, relative to root; None for any other."""
    address = urlparse(url)
    if address.scheme == "file":
        try:
            relative = Path(unquote(address.path)).resolve().relative_to(root)
        except ValueError:
            return None
        candidates = [relative.as_posix()]
    elif address.scheme in ("http", "https"):
        path = unquote(address.path).lstrip("/")
        match = FINGERPRINT.match(path)
        candidates = [path] + ([match["name"] + ".js"] if match else [])
    else:
        return None
    for candidate in candidates:
        if candidate.split("/")[0] not in JS_SKIP and (root / candidate).is_file():
            return candidate
    return None


def js_lines(root: Path, dirs: list[str]) -> dict[str, list[bool]]:
    """Each script's code lines, covered or not, from every V8 coverage file in dirs.

    V8 gives ranges of characters with counts, function by function and block by block, and a
    take after the first lists only the functions that ran since. A line counts as covered when
    any character of it ran in any entry, from either run. Block counts aren't branches (not
    every block is one, and an empty branch has none), so there are no branch figures.
    """
    root = root.resolve()
    scripts = {
        p.relative_to(root).as_posix(): Script(p)
        for p in sorted(root.rglob("*.js"))
        if p.relative_to(root).parts[0] not in JS_SKIP
    }
    mismatched: set[str] = set()
    for directory in dirs:
        for path in sorted(Path(directory).glob("*.json")):
            for entry in json.loads(path.read_text(encoding="utf-8")).get("result", []):
                name = js_file(root, entry.get("url", ""))
                if name and not scripts[name].add(entry.get("functions", [])):
                    mismatched.add(name)
    for name in sorted(mismatched):
        print(
            f"warning: {name}: coverage offsets don't fit the file (changed since the run?)",
            file=sys.stderr,
        )
    # A browser that compiled a script before its coverage started gives only function counts:
    # the figures then read high, and change from run to run (F-0307).
    for name, script in scripts.items():
        if script.without_blocks:
            print(
                f"warning: {name}: {script.without_blocks} functions ran without block ranges"
                " (counted as wholly covered)",
                file=sys.stderr,
            )
    return {name: script.covered() for name, script in scripts.items()}


def js_rows(files: dict[str, list[bool]]) -> list[str]:
    """The JavaScript area: a row for the public scripts and one for admin/, then the lowest."""

    def lines(hits: list[bool]) -> list[tuple[bool, int, int]]:
        return [(hit, 0, 0) for hit in hits]

    def folder(name: str) -> str:
        return name.split("/")[0] + "/" if "/" in name else "(public scripts)"

    folders = sorted({folder(n) for n in files}, key=lambda f: (f.endswith("/"), f))
    out = [row(JS, lines([hit for hits in files.values() for hit in hits]))]
    for f in folders:
        mine = [
            hit for name, hits in files.items() if folder(name) == f for hit in hits
        ]
        out.append(row("  " + f, lines(mine)))
    lowest = sorted(
        (name for name in files if files[name]),
        key=lambda n: (sum(files[n]) / len(files[n]), -len(files[n]), n),
    )[:JS_LOWEST]
    out.append(f"Lowest {JS} files:")
    out += [row("  " + name, lines(files[name])) for name in lowest]
    return out


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Lines and branches covered by area (T-0218)."
    )
    parser.add_argument("reports", nargs="*", help="Cobertura reports")
    parser.add_argument("--js-root", type=Path, help="the scripts' folder, wwwroot/")
    parser.add_argument(
        "--js",
        action="append",
        default=[],
        metavar="DIR",
        help="a folder of V8 coverage files; repeat for more",
    )
    args = parser.parse_args()
    if not args.reports and not args.js_root:
        parser.print_usage(sys.stderr)
        return 2
    areas = read(args.reports)
    projects = sorted({name.split("/")[0] for name in areas})
    print(f"{'Area':<36} {'Lines':<21}  {'Branches':<21}")
    for project in projects:
        mine = sorted(
            (name for name in areas if name.split("/")[0] == project),
            key=lambda a: (TOP_LEVEL in a, a.lower()),
        )
        print(row(project, [v for name in mine for v in areas[name].values()]))
        for name in mine:
            if name != project:
                print(row("  " + name.split("/", 1)[1], list(areas[name].values())))
    if areas:
        print(row("All", [v for lines in areas.values() for v in lines.values()]))
        print("Branches: at least this many; the suites' reports can't say more.")
    if args.js_root:
        for line in js_rows(js_lines(args.js_root, args.js)):
            print(line)
        print(f"{JS}: lines the browser tests or the unit tests ran (V8); no branches.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

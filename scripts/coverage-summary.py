#!/usr/bin/env python3
"""Lines and branches covered by area, merged from the suites' Cobertura reports (T-0218).

`just coverage` runs every suite and prints this. An area is a project, and for Weesite.Web each
of its top folders (Admin, Agents, Analytics...), its top-level files together.

A line counts once, however many suites and classes list it (lambdas, partial classes): covered
if any of them ran it. Branches can't be merged exactly from Cobertura, which says how many of a
line's branches a suite took but not which: a line gets the most any one suite took, so the
branch figures are a lower bound. (The coverage extension's own merge, `merge-coverage`, loses
about a fifth of the branches, and its binary `.coverage` format has none: neither helps.)

Standard library only:

    scripts/coverage-summary.py <report.cobertura.xml>...
"""

import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import PurePath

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


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__.strip().splitlines()[-1].strip(), file=sys.stderr)
        return 2
    areas = read(sys.argv[1:])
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
    print(row("All", [v for lines in areas.values() for v in lines.values()]))
    print("Branches: at least this many; the suites' reports can't say more.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

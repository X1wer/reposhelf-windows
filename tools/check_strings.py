# SPDX-FileCopyrightText: 2026 RepoShelf contributors
# SPDX-License-Identifier: GPL-3.0-or-later
"""Checks the interface texts: both languages have the same keys and placeholders, and every key the code or XAML
uses exists (including keys built from enum names, such as Category_<id> and Warn_<kind>). Every button must also have a
name that a screen reader can read.

    python -X utf8 -I tools/check_strings.py
"""
from __future__ import annotations

import json
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "RepoShelf.App"
CORE = ROOT / "src" / "RepoShelf.Core"

# Keys composed at run time: prefix -> the enum or list whose member names complete them.
DYNAMIC = {
    "Category_": ["communication", "development", "education", "games", "graphics", "internet", "maps", "multimedia",
                  "productivity", "reading", "science", "security", "system", "utilities", "other"],
    "Type_": ("Catalog/CatalogModels.cs", "InstallType"),
    "Warn_": ("Apps/AppModels.cs", "WarningKind"),
    "HistoryKind_": ("Apps/Stores.cs", "HistoryKind"),
    "CatalogRefresh_": ("Catalog/CatalogStore.cs", "CatalogRefreshOutcome"),
}


def enum_members(file: str, name: str) -> list[str]:
    text = (CORE / file).read_text(encoding="utf-8")
    body = re.search(r"public enum " + name + r"\s*\{(.*?)\}", text, re.S)
    if not body:
        raise SystemExit(f"enum {name} not found in {file}")
    lines = re.sub(r"///.*", "", body.group(1))
    return [m.group(1) for m in re.finditer(r"^\s*([A-Z][A-Za-z0-9]*)\s*,?\s*$", lines, re.M)]


def placeholders(s: str) -> set[str]:
    return set(re.findall(r"\{(\d+)[^}]*\}", s))


def unnamed_buttons(path: pathlib.Path) -> list[str]:
    """Buttons whose content is not a plain text need AutomationProperties.Name: a screen reader cannot name a panel."""
    found = []
    for e in ET.parse(path).iter():
        kind = e.tag.rsplit("}", 1)[-1]
        if kind not in ("Button", "ToggleButton", "RepeatButton", "RadioButton", "CheckBox"):
            continue
        if not e.get("AutomationProperties.Name") and not e.get("Content") and not (e.text or "").strip():
            found.append(f"{path.name}: {kind} without a readable name ({e.get('Command') or e.get('Style') or 'no command'})")
    return found


def main() -> int:
    problems: list[str] = []
    langs = {}
    for lang in ("en", "hu"):
        langs[lang] = json.loads((APP / "Localization" / f"Strings.{lang}.json").read_text(encoding="utf-8"))
    en, hu = langs["en"], langs["hu"]
    for k in sorted(set(en) ^ set(hu)):
        problems.append(f"only in {'en' if k in en else 'hu'}: {k}")
    for k in sorted(set(en) & set(hu)):
        if placeholders(en[k]) != placeholders(hu[k]):
            problems.append(f"placeholders differ: {k}")
        if not hu[k].strip() or not en[k].strip():
            problems.append(f"empty text: {k}")

    used: set[str] = set()
    for path in list(APP.rglob("*.cs")) + list(APP.rglob("*.xaml")):
        if "obj" in path.parts or "bin" in path.parts:
            continue
        text = path.read_text(encoding="utf-8")
        used.update(re.findall(r'Loc\.(?:Get|F)\("([A-Za-z0-9_]+)"\s*[,)]', text))
        # Loc.Get(condition ? "Key_A" : "Key_B")
        for pair in re.findall(r'\? "([A-Z][A-Za-z]+_[A-Za-z0-9_]+)" : "([A-Z][A-Za-z]+_[A-Za-z0-9_]+)"', text):
            used.update(pair)
        used.update(k for k in re.findall(r"\{l:T ([A-Za-z0-9_]+)\}", text) if k != "Key")
        if path.suffix == ".xaml":
            problems.extend(unnamed_buttons(path))
    for prefix, source in DYNAMIC.items():
        members = source if isinstance(source, list) else enum_members(*source)
        used.update(prefix + m for m in members)
    for k in sorted(used - set(en)):
        problems.append(f"used but missing: {k}")
    unused = sorted(set(en) - used)
    for p in problems:
        print("ERROR:", p)
    if unused:
        print("NOTE: unused keys:", ", ".join(unused))
    print(f"{len(en)} keys, {len(used)} used, {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())

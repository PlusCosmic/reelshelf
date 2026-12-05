#!/usr/bin/env python3
"""Writes mobile/ios/Shared/Localizable.xcstrings from the `String(localized:defaultValue:)` entries in
mobile/ios/Shared/Strings.swift, so the typed `L10n` wrapper and the catalog never disagree. Interpolations become
`%@` (every `L10n` interpolation is a string), numbered when an entry has more than one. CI fails when running this
changes the catalog.

Usage: generate-strings-catalog.py [--check]
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SOURCE = ROOT / "Shared" / "Strings.swift"
CATALOG = ROOT / "Shared" / "Localizable.xcstrings"
START = re.compile(r'String\(localized:\s*"([^"]+)",\s*defaultValue:\s*"')


def read_value(text, index):
    """The format string of a Swift string literal starting at `index`, and where it ends."""
    parts = []
    placeholders = 0
    while True:
        char = text[index]
        if char == '"':
            return "".join(parts), placeholders, index
        if char == "\\":
            following = text[index + 1]
            if following == "(":
                depth = 1
                index += 2
                while depth:
                    if text[index] == "(":
                        depth += 1
                    elif text[index] == ")":
                        depth -= 1
                    index += 1
                placeholders += 1
                parts.append("\u0000")
                continue
            parts.append({"n": "\n", "t": "\t", '"': '"', "\\": "\\"}.get(following, following))
            index += 2
            continue
        parts.append("%%" if char == "%" else char)
        index += 1


def entries(text):
    found = {}
    for match in START.finditer(text):
        key = match.group(1)
        value, placeholders, _ = read_value(text, match.end())
        if placeholders > 1:
            counter = iter(range(1, placeholders + 1))
            value = re.sub("\u0000", lambda _: f"%{next(counter)}$@", value)
        else:
            value = value.replace("\u0000", "%@")
        if key in found and found[key] != value:
            sys.exit(f"{key} has two different values")
        found[key] = value
    return found


def catalog(found):
    strings = {}
    for key in sorted(found):
        strings[key] = {
            "extractionState": "manual",
            "localizations": {"en": {"stringUnit": {"state": "translated", "value": found[key]}}},
        }
    return json.dumps({"sourceLanguage": "en", "strings": strings, "version": "1.0"}, indent=2, ensure_ascii=False) + "\n"


def main():
    output = catalog(entries(SOURCE.read_text(encoding="utf-8")))
    if "--check" in sys.argv:
        current = CATALOG.read_text(encoding="utf-8") if CATALOG.exists() else ""
        if current != output:
            sys.exit("Localizable.xcstrings is out of date; run mobile/ios/scripts/generate-strings-catalog.py")
        return
    CATALOG.write_text(output, encoding="utf-8")


if __name__ == "__main__":
    main()

# SPDX-FileCopyrightText: 2026 RepoShelf contributors
# SPDX-License-Identifier: GPL-3.0-or-later
"""Checks that a published single-file program does not contain the path of the folder it was built in, nor the home
folder of the person who built it (compilers write such paths into debug data). The parts of the program are compressed,
so they are unpacked in memory first; searching the file itself would find nothing.

    python -X utf8 -I tools/check_bundle.py artifacts/publish/win-x64/RepoShelf.exe
"""
from __future__ import annotations

import io
import pathlib
import struct
import sys
import zlib

# Marks the bundle header's address in the host program (dotnet/runtime, bundle_marker.cpp).
MARKER = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")


def parts(data: bytes):
    """Yields (name, content) of every file in the single-file bundle."""
    at = data.find(MARKER)
    if at < 8:
        raise SystemExit("not a .NET single-file program")
    f = io.BytesIO(data)
    f.seek(struct.unpack("<q", data[at - 8:at])[0])

    def read(fmt: str):
        return struct.unpack(fmt, f.read(struct.calcsize(fmt)))

    def text() -> str:
        length = shift = 0
        while True:
            b = f.read(1)[0]
            length |= (b & 127) << shift
            shift += 7
            if b < 128:
                return f.read(length).decode("utf-8")

    major, _, count = read("<IIi")
    if major < 6:
        raise SystemExit(f"unknown bundle version {major}")
    text()  # bundle id
    read("<qqqqQ")  # deps.json and runtimeconfig.json positions, flags
    for _ in range(count):
        offset, size, packed = read("<qqq")
        f.read(1)  # file type
        name = text()
        content = data[offset:offset + (packed or size)]
        if packed:
            content = zlib.decompress(content, -15)
        if len(content) != size:
            raise SystemExit(f"damaged part: {name}")
        yield name, content


def main(argv: list[str]) -> int:
    program = pathlib.Path(argv[0])
    data = program.read_bytes()
    root = pathlib.Path(__file__).resolve().parent.parent
    folders = {str(root), str(pathlib.Path.home())}
    needles = [n for folder in folders for n in (folder.encode("utf-8").lower(), folder.encode("utf-16le").lower())]
    count = own = 0
    problems = []
    for name, content in [(program.name, data), *parts(data)]:
        count += 1
        own += name.startswith("RepoShelf")
        lower = content.lower()
        if any(n in lower for n in needles):
            problems.append(name)
    for name in problems:
        print(f"ERROR: {name} contains a folder path of this computer")
    if own < 3:  # the program itself, RepoShelf.dll and RepoShelf.Core.dll
        problems.append("own parts missing")
        print("ERROR: the program's own parts were not found, so nothing was checked")
    print(f"{program.name}: {count} parts checked, {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

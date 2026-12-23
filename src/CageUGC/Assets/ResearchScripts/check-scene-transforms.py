# SPDX-License-Identifier: GPL-3.0-only

"""Verify instance transforms in a saved local GIL without modifying the file."""

import argparse
import json
import math
import sys
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path, help="Saved GIL file")
    parser.add_argument("wire_tools", type=Path, help="Existing Miliastra-Tools checkout")
    parser.add_argument("expected", type=Path, help="JSON with levelId, levelName and entities keyed by GUID")
    args = parser.parse_args()

    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    document = GilDocument.load(args.gil)
    document.validate_roundtrip()
    top = document.top_fields()
    name = (first_bytes(top, 2) or b"").decode()
    level_id = first_varint(top, 1)
    if (level_id, name) != (expected["levelId"], expected["levelName"]):
        parser.error(f"GIL identity mismatch: {level_id} {name}")

    results = []
    scene_objects = document.scene_objects()
    if not expected["entities"]:
        parser.error("provide at least one expected entity transform")
    for guid, fields in expected["entities"].items():
        matches = [item for item in scene_objects if str(item.object_id) == guid]
        if len(matches) != 1:
            parser.error(f"expected a unique instance with GUID {guid}")
        item = matches[0]
        if not fields or fields.keys() - {"position", "rotation", "scale"}:
            parser.error(f"invalid transform fields for {guid}")
        for key, vector in fields.items():
            if not isinstance(vector, list) or len(vector) != 3 or not all(
                type(value) in (int, float) and math.isfinite(value) for value in vector
            ):
                parser.error(f"expected a finite three-axis {key} for {guid}")
        actual = {key: getattr(item.transform, key).as_tuple() for key in fields}
        differences = [key for key, vector in fields.items() if not all(
            math.isclose(current, wanted, rel_tol=0.0, abs_tol=0.00005)
            for current, wanted in zip(actual[key], vector)
        )]
        results.append({"guid": item.object_id, "name": item.name,
                        "actual": actual, "differences": differences})

    verified = not any(item["differences"] for item in results)
    print(json.dumps({"verified": verified, "levelId": level_id, "levelName": name,
                      "sha256": document.sha256, "entities": results}, ensure_ascii=False, indent=2))
    return 0 if verified else 1


if __name__ == "__main__":
    raise SystemExit(main())

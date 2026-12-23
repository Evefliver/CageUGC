# SPDX-License-Identifier: GPL-3.0-only

"""Verify saved entity-graph mounts on component templates and scene entities."""

import argparse
import json
import sys
from pathlib import Path


# Each object table stores transform and entity metadata under a different field.
SCOPES = {"template": (4, 7), "scene": (5, 6)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path)
    parser.add_argument("wire_tools", type=Path, help="Miliastra-Tools checkout")
    parser.add_argument("expected", type=Path, help="JSON with levelId, levelName and mounts")
    args = parser.parse_args()

    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.gil.document import _parse
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    document = GilDocument.load(args.gil)
    document.validate_roundtrip()
    top = document.top_fields()
    name = (first_bytes(top, 2) or b"").decode()
    level_id = first_varint(top, 1)
    if (level_id, name) != (expected["levelId"], expected["levelName"]):
        parser.error(f"GIL identity mismatch: {level_id} {name}")
    if not expected["mounts"]:
        parser.error("Expected at least one mount")

    def read_mounts(scope, guid):
        table, metadata = SCOPES[scope]
        objects = [_parse(field.value, "object") for field in _parse(document.top_data(table) or b"", scope)
                   if field.number == 1 and field.wire_type == 2]
        hosts = [obj for obj in objects if first_varint(obj, 1) == guid]
        if len(hosts) != 1:
            parser.error(f"Expected one {scope} host with ID {guid}")
        blocks = [_parse(field.value, "entity metadata") for field in hosts[0]
                  if field.number == metadata and field.wire_type == 2]
        graph_blocks = [block for block in blocks if first_varint(block, 1) == 3]
        if not graph_blocks:
            return []
        if len(graph_blocks) != 1:
            parser.error(f"Expected one graph metadata block for {scope} host {guid}")
        graph_mounts = _parse(first_bytes(graph_blocks[0], 13) or b"", "graph mounts")
        entries = [_parse(field.value, "graph mount") for field in graph_mounts
                   if field.number == 1 and field.wire_type == 2]
        refs = [_parse(first_bytes(entry, 1) or b"", "mount reference") for entry in entries]
        ids = [first_varint(ref, 2) for ref in refs if first_varint(ref, 1) == 1]
        if any(graph is None or graph <= 0 for graph in ids):
            parser.error(f"Invalid graph ID on {scope} host {guid}")
        return sorted(ids)

    results = []
    for mount in expected["mounts"]:
        scope, guid, required = mount["scope"], mount["guid"], mount["graphIds"]
        if scope not in SCOPES or type(guid) is not int or guid <= 0 or not isinstance(required, list) or any(
            type(graph) is not int or graph <= 0 for graph in required
        ):
            parser.error("Each mount requires a template or scene scope, integer GUID and integer graph IDs")
        actual = read_mounts(scope, guid)
        results.append({"scope": scope, "guid": guid, "expected": sorted(required), "actual": actual,
                        "verified": actual == sorted(required)})

    verified = all(result["verified"] for result in results)
    print(json.dumps({"verified": verified, "levelId": level_id, "levelName": name,
                      "sha256": document.sha256, "mounts": results}, ensure_ascii=False, indent=2))
    return 0 if verified else 1


if __name__ == "__main__":
    raise SystemExit(main())

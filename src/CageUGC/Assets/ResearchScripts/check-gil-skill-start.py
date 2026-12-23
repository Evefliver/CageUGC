# SPDX-License-Identifier: GPL-3.0-only

"""Read back saved role skill slots and instant start notifications."""

import argparse
import json
import sys
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path)
    parser.add_argument("wire_tools", type=Path, help="Miliastra-Tools checkout")
    parser.add_argument("expected", type=Path)
    args = parser.parse_args()

    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.gil.document import _parse
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    doc = GilDocument.load(args.gil)
    doc.validate_roundtrip()
    top = doc.top_fields()
    identity = (first_varint(top, 1), (first_bytes(top, 2) or b"").decode())
    if identity != (expected["levelId"], expected["levelName"]):
        parser.error(f"GIL identity mismatch: {identity}")
    if not expected["slots"] or any(s["slot"] not in ("normal", "active-1") for s in expected["slots"]):
        parser.error("Expected one or more normal or active-1 skill slots")

    def children(fields, number):
        return [_parse(f.value, f"field {number}") for f in fields if f.number == number and f.wire_type == 2]

    def block(fields, *path):
        for number in path:
            fields = _parse(first_bytes(fields, number) or b"", f"field {number}")
        return fields

    def one(items, number, value):
        matches = [item for item in items if first_varint(item, number) == value]
        if len(matches) > 1:
            parser.error(f"Duplicate field {number} ID {value}")
        return matches[0] if matches else []

    assets = children(_parse(doc.top_data(15) or b"", "assets"), 1)
    klass = one(assets, 1, expected["classId"])
    binding_blocks = [block(item, 34, 1) for item in children(klass, 4) if first_bytes(item, 34)]
    if len(binding_blocks) > 1:
        parser.error("Duplicate class skill binding blocks")
    bindings = binding_blocks[0] if binding_blocks else []
    graphs = [block(record, 1) for record in children(_parse(doc.top_data(10) or b"", "graphs"), 1)]

    def graph_payload(graph):
        nodes = children(graph, 3)
        notify = [node for node in nodes if first_varint(block(node, 2), 5) == 200039]
        if len(notify) != 1:
            return None
        pins = [pin for pin in children(notify[0], 4) if first_varint(block(pin, 1), 1) == 3]
        param1 = [pin for pin in pins if first_varint(block(pin, 1), 2) in (None, 0)]
        if len(param1) != 1:
            return None
        payload = first_bytes(block(param1[0], 3, 105), 1)
        return payload.decode() if payload is not None else ""

    results = []
    for want in expected["slots"]:
        slot = block(bindings, 2) if want["slot"] == "normal" else one(children(bindings, 4), 1, 11)
        skill_id = first_varint(slot, 2)
        skill = one(assets, 1, skill_id) if skill_id is not None else []
        tracks = [block(item, 30, 1) for item in children(skill, 4) if first_bytes(item, 30)]
        start_graph_ids = [first_varint(event, 1) for track in tracks for event in children(track, 5)]
        matches = [graph for graph in graphs if first_varint(block(graph, 1), 5) == want["graphId"]]
        payload = graph_payload(matches[0]) if len(matches) == 1 else None
        actual = {"skillId": skill_id, "startGraphIds": start_graph_ids, "parameter1": payload}
        verified = (skill_id == want["skillId"] and start_graph_ids.count(want["graphId"]) == 1
                    and payload == want["parameter1"])
        results.append({"expected": want, "actual": actual, "verified": verified})

    verified = all(row["verified"] for row in results)
    print(json.dumps({"verified": verified, "levelId": identity[0], "levelName": identity[1],
                      "sha256": doc.sha256, "classId": expected["classId"], "slots": results},
                     ensure_ascii=False, indent=2))
    return 0 if verified else 1


if __name__ == "__main__":
    raise SystemExit(main())

# SPDX-License-Identifier: GPL-3.0-only

"""Check integer, boolean, string, empty entity and empty entity list variables on named GIL hosts."""

import argparse
import json
import sys
from pathlib import Path


SCOPES = {"template": (4, 8), "scene": (5, 7)}
TYPES = {"整数": (3, 13, int), "布尔值": (4, 14, bool), "实体": (1, 11, type(None)),
         "字符串": (6, 16, str), "实体列表": (13, 23, list)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path)
    parser.add_argument("wire_tools", type=Path, help="Miliastra-Tools checkout")
    parser.add_argument("expected", type=Path, help="JSON with levelId, levelName and hosts")
    args = parser.parse_args()
    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.gil.document import _parse
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    def children(fields, number, name):
        return [_parse(field.value, name) for field in fields if field.number == number and field.wire_type == 2]

    doc = GilDocument.load(args.gil)
    doc.validate_roundtrip()
    level_id = first_varint(doc.top_fields(), 1)
    level_name = (first_bytes(doc.top_fields(), 2) or b"").decode()
    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    if (level_id, level_name) != (expected["levelId"], expected["levelName"]):
        parser.error(f"GIL identity mismatch: {level_id} {level_name}")
    if not expected["hosts"]:
        parser.error("Expected at least one host")

    results = []
    for spec in expected["hosts"]:
        scope, guid, variables = spec["scope"], spec["guid"], spec["variables"]
        if scope not in SCOPES or type(guid) is not int or guid <= 0 or not variables:
            parser.error("Each host requires a known scope, positive integer GUID and expected variables")
        table, metadata_field = SCOPES[scope]
        objects = children(_parse(doc.top_data(table) or b"", scope), 1, "object")
        hosts = [obj for obj in objects if first_varint(obj, 1) == guid]
        if len(hosts) != 1:
            parser.error(f"Expected one {scope} host with ID {guid}")
        entries = [entry for metadata in children(hosts[0], metadata_field, "metadata")
                   for wrapper in children(metadata, 11, "custom variables")
                   for entry in children(wrapper, 1, "variable")]
        for name, variable in variables.items():
            kind, initial = variable["type"], variable["initial"]
            if (not name or kind not in TYPES or type(initial) is not TYPES[kind][2]
                    or (kind == "实体列表" and initial != [])):
                parser.error("Expected named integers, booleans, strings, entity variables with no initial value or empty entity lists")
            expected_tag, value_field, _ = TYPES[kind]
            want = {"type": kind, "initial": initial}
            matches = [entry for entry in entries if first_bytes(entry, 2) == name.encode()]
            actual = None
            if len(matches) == 1:
                entry = matches[0]
                tag = first_varint(entry, 3)
                # Field 4 carries the configured VarBase. Field 6 may encode a type default even when nonzero.
                value = _parse(first_bytes(entry, 4) or b"", "configured variable value")
                payload = first_bytes(value, value_field)
                if tag == expected_tag and tag == first_varint(value, 1) and payload is not None:
                    if kind == "整数":
                        number = first_varint(_parse(payload, "integer"), 1) or 0
                        actual = {"type": kind, "initial": number - 2**64 if number >= 2**63 else number}
                    elif kind == "布尔值":
                        flag = first_varint(_parse(payload, "boolean"), 1) or 0
                        if flag in (0, 1):
                            actual = {"type": kind, "initial": bool(flag)}
                    elif kind == "字符串":
                        encoded = first_bytes(_parse(payload, "string"), 1) if payload else b""
                        if encoded is not None:
                            actual = {"type": kind, "initial": encoded.decode()}
                    elif not payload:
                        actual = {"type": kind, "initial": [] if kind == "实体列表" else None}
            results.append({"scope": scope, "guid": guid, "name": name,
                            "expected": want, "actual": actual, "verified": actual == want})

    verified = all(row["verified"] for row in results)
    print(json.dumps({"verified": verified, "levelId": level_id, "levelName": level_name,
                      "sha256": doc.sha256, "variables": results}, ensure_ascii=False, indent=2))
    return 0 if verified else 1


if __name__ == "__main__":
    raise SystemExit(main())

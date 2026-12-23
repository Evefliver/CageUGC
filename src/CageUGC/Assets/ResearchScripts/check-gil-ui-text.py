# SPDX-License-Identifier: GPL-3.0-only

"""Check the saved text and parent group of GIL interface widgets."""

import argparse
import json
import sys
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path)
    parser.add_argument("wire_tools", type=Path, help="Miliastra-Tools checkout")
    parser.add_argument("expected", type=Path, help="JSON with levelId, levelName and widgets")
    args = parser.parse_args()
    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.gil.document import _parse
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    def nested(fields, number, name):
        return _parse(first_bytes(fields, number) or b"", name)

    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    doc = GilDocument.load(args.gil)
    doc.validate_roundtrip()
    top = doc.top_fields()
    level_id = first_varint(top, 1)
    level_name = (first_bytes(top, 2) or b"").decode()
    if (level_id, level_name) != (expected["levelId"], expected["levelName"]):
        parser.error(f"GIL identity mismatch: {level_id} {level_name}")
    widgets = expected["widgets"]
    if not widgets or len({item["guid"] for item in widgets}) != len(widgets):
        parser.error("Provide one or more distinct widget GUIDs")

    records = [_parse(field.value, "UI widget") for field in _parse(doc.top_data(9) or b"", "UI table")
               if field.number == 502 and field.wire_type == 2]
    results = []
    for widget in widgets:
        guid, parent, name, text = (widget[key] for key in ("guid", "parentGuid", "name", "text"))
        if type(guid) is not int or guid <= 0 or (parent is not None and (type(parent) is not int or parent <= 0)):
            parser.error("Use a positive widget GUID and a positive parent GUID, or null for a standalone template")
        if not isinstance(name, str) or not name or not isinstance(text, str):
            parser.error("Provide a nonempty widget name and the exact saved text")
        matches = [record for record in records if first_varint(record, 501) == guid]
        actual = None
        if len(matches) == 1:
            record = matches[0]
            components = [_parse(field.value, "UI component") for field in record
                          if field.number == 505 and field.wire_type == 2]
            names = [first_bytes(nested(c, 12, "widget name"), 501) for c in components
                     if first_bytes(c, 12) is not None]
            fields = [nested(nested(c, 503, "text settings"), 19, "text properties") for c in components
                      if first_bytes(c, 19) is not None]
            values = [first_bytes(nested(field, 505, "text body"), 501) for field in fields]
            if len(names) == len(values) == 1 and names[0] is not None and values[0] is not None:
                actual = {"guid": guid, "parentGuid": first_varint(record, 504),
                          "name": names[0].decode(), "text": values[0].decode()}
        wanted = {"guid": guid, "parentGuid": parent, "name": name, "text": text}
        results.append({"expected": wanted, "actual": actual, "verified": actual == wanted})

    verified = all(result["verified"] for result in results)
    print(json.dumps({"verified": verified, "levelId": level_id, "levelName": level_name,
                      "sha256": doc.sha256, "widgets": results}, ensure_ascii=False, indent=2))
    return 0 if verified else 1


if __name__ == "__main__":
    raise SystemExit(main())

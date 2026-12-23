# SPDX-License-Identifier: GPL-3.0-only

"""Verify preset points, player spawns and configured global timers in a saved GIL."""

import argparse
import json
import math
import struct
import sys
from pathlib import Path


def same_vector(actual, expected):
    return len(expected) == 3 and all(
        math.isclose(value, wanted, rel_tol=0.0, abs_tol=0.001) for value, wanted in zip(actual, expected)
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gil", type=Path)
    parser.add_argument("wire_tools", type=Path)
    parser.add_argument("expected", type=Path)
    args = parser.parse_args()

    sys.path.insert(0, str(args.wire_tools.resolve(strict=True)))
    from miliastra_core.gil import GilDocument
    from miliastra_core.gil.document import _parse, _read_vec3
    from miliastra_core.protobuf.wire import first_bytes, first_varint

    def entries(data, field, context):
        return [_parse(bytes(item.value), context) for item in _parse(data or b"", context)
                if item.number == field and item.wire_type == 2]

    def text(fields, field):
        return (first_bytes(fields, field) or b"").decode("utf-8")

    document = GilDocument.load(args.gil)
    document.validate_roundtrip()
    expected = json.loads(args.expected.read_text(encoding="utf-8"))
    top = document.top_fields()
    level_id, level_name = first_varint(top, 1), text(top, 2)
    if level_id != expected["levelId"] or level_name != expected["levelName"]:
        parser.error(f"Expected {expected['levelId']} {expected['levelName']}, got {level_id} {level_name}.")

    def read_timer_host(guid):
        if type(guid) is not int or guid <= 0:
            parser.error("timerHostGuid must be a positive scene entity GUID.")
        hosts = [obj for obj in entries(document.top_data(5), 1, "scene entity")
                 if first_varint(obj, 1) == guid]
        # The native course stores a separate global timer component on its level entity.
        components = [block for host in hosts for field in host
                      if field.number == 7 and field.wire_type == 2
                      for block in [_parse(field.value, "scene component")]
                      if first_varint(block, 1) == 16 and first_bytes(block, 26) is not None]
        names = []
        if len(components) == 1:
            payload = _parse(first_bytes(components[0], 26), "global timer component")
            names = [field.value.decode("utf-8") for field in payload
                     if field.number == 1 and field.wire_type == 2]
        required = expected.get("initialTimers", [timer["name"] for timer in expected["timers"]])
        if not isinstance(required, list) or any(not isinstance(name, str) or not name for name in required):
            parser.error("initialTimers must be a list of nonempty timer names.")
        verified = len(hosts) == len(components) == 1 and sorted(names) == sorted(required)
        return {"guid": guid, "expectedInitialTimers": required, "initialTimers": names, "verified": verified}

    def read_spawns(required):
        if not isinstance(required, list) or not required or any(
            type(guid) is not int or guid <= 0 for guid in required
        ):
            parser.error("spawnPresetGuids must contain positive preset point GUIDs in spawn order.")
        groups = entries(document.top_data(11), 3, "player spawn configuration")
        actual = [first_varint(_parse(field.value, "player spawn entry"), 2)
                  for group in groups for field in group if field.number == 2 and field.wire_type == 2]
        known_points = {first_varint(point, 1) for point in points}
        return {"expected": required, "actual": actual, "verified": len(groups) == 1 and
                actual == required and all(guid in known_points for guid in actual)}

    points = [_parse(bytes(item.value), "preset point")
              for section in entries(document.top_data(11), 5, "preset point section")
              for item in section if item.number == 1 and item.wire_type == 2]
    timers = entries(document.top_data(12), 1, "global timer")

    point_results = []
    for point in expected["points"]:
        matches = [item for item in points if first_varint(item, 1) == point["guid"]]
        actual = None
        if len(matches) == 1:
            match = matches[0]
            actual = {
                "guid": first_varint(match, 1), "name": text(match, 501),
                "position": _read_vec3(first_bytes(match, 2)).as_tuple(),
                "rotation": _read_vec3(first_bytes(match, 3)).as_tuple(),
            }
        confirmed = actual is not None and actual["name"] == point["name"] and all(
            same_vector(actual[key], point[key]) for key in ("position", "rotation")
        )
        point_results.append({"expected": point, "actual": actual, "verified": confirmed})

    timer_results = []
    for timer in expected["timers"]:
        matches = [item for item in timers if text(item, 1) == timer["name"]]
        actual = None
        if len(matches) == 1:
            match = matches[0]
            duration = next((item.value for item in match if item.number == 2 and item.wire_type == 5), None)
            actual = {"name": timer["name"], "countdown": first_varint(match, 3) == 1,
                      "seconds": struct.unpack("<f", duration)[0] if duration is not None else None}
        confirmed = actual is not None and actual["seconds"] is not None and (
            actual["countdown"] == timer["countdown"] and math.isclose(actual["seconds"], timer["seconds"], abs_tol=0.001)
        )
        timer_results.append({"expected": timer, "actual": actual, "verified": confirmed})

    timer_host = read_timer_host(expected["timerHostGuid"]) if "timerHostGuid" in expected else None
    spawns = read_spawns(expected["spawnPresetGuids"]) if "spawnPresetGuids" in expected else None
    checks = point_results + timer_results + [check for check in (timer_host, spawns) if check is not None]
    verified = bool(checks) and all(item["verified"] for item in checks)
    result = {"verified": verified, "levelId": level_id, "levelName": level_name, "sha256": document.sha256,
              "points": point_results, "timers": timer_results}
    if timer_host is not None:
        result["timerHost"] = timer_host
    if spawns is not None:
        result["spawns"] = spawns
    print(json.dumps(result, ensure_ascii=False, indent=2))
    raise SystemExit(0 if verified else 1)


if __name__ == "__main__":
    main()

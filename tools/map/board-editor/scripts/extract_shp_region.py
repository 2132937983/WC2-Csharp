#!/usr/bin/env python3
"""Extract polygon rings intersecting a lon/lat rectangle from a SHP file."""

import argparse
import json
import struct
from pathlib import Path


def normalized_longitude(value):
    return value - 360.0 if value > 180.0 else value


def intersects(points, bounds):
    west, south, east, north = bounds
    return any(west <= x <= east and south <= y <= north for x, y in points)


def read_region_parts(path, bounds):
    parts = []
    with path.open("rb") as shp:
        shp.seek(100)
        while True:
            header = shp.read(8)
            if len(header) != 8:
                break
            _, length_words = struct.unpack(">2i", header)
            content = shp.read(length_words * 2)
            if len(content) < 44 or struct.unpack_from("<i", content, 0)[0] != 5:
                continue
            part_count, point_count = struct.unpack_from("<2i", content, 36)
            offsets = list(struct.unpack_from(f"<{part_count}i", content, 44))
            point_offset = 44 + part_count * 4
            points = [
                (normalized_longitude(x), y)
                for x, y in (
                    struct.unpack_from("<2d", content, point_offset + index * 16)
                    for index in range(point_count)
                )
            ]
            offsets.append(point_count)
            for index in range(part_count):
                part = points[offsets[index]:offsets[index + 1]]
                if len(part) >= 3 and intersects(part, bounds):
                    parts.append(part)
    return parts


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("input", type=Path)
    parser.add_argument("--bounds", type=float, nargs=4, required=True,
                        metavar=("WEST", "SOUTH", "EAST", "NORTH"))
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--name", required=True)
    args = parser.parse_args()

    parts = read_region_parts(args.input, args.bounds)
    if not parts:
        raise ValueError(f"no polygons intersect {tuple(args.bounds)}")
    document = {
        "type": "FeatureCollection",
        "attribution": "GSHHG 2.3.7, Paul Wessel and Walter H. F. Smith",
        "features": [{
            "type": "Feature",
            "properties": {"name": args.name},
            "geometry": {
                "type": "MultiPolygon",
                "coordinates": [[[list(point) for point in part]] for part in parts],
            },
        }],
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(
        json.dumps(document, ensure_ascii=True, separators=(",", ":")),
        encoding="utf-8",
    )
    print(f"{args.name}: {len(parts)} polygons")


if __name__ == "__main__":
    main()

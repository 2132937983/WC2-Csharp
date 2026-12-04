#!/usr/bin/env python3
"""Bootstrap WC2 polygon domains from an existing layered world SVG."""

import argparse
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path


NUMBER = r"-?(?:\d+\.?\d*|\.\d+)(?:e[-+]?\d+)?"


def parse_path(data):
    tokens = re.findall(rf"[MLZ]|{NUMBER}", data, flags=re.IGNORECASE)
    points = []
    command = None
    index = 0
    while index < len(tokens):
        if tokens[index].upper() in {"M", "L", "Z"}:
            command = tokens[index].upper()
            index += 1
            if command == "Z":
                continue
        if command not in {"M", "L"} or index + 1 >= len(tokens):
            index += 1
            continue
        points.append([round(float(tokens[index]), 3), round(float(tokens[index + 1]), 3)])
        index += 2
        if command == "M":
            command = "L"
    if len(points) >= 3 and points[0] != points[-1]:
        points.append(points[0])
    return points


def local_name(tag):
    return tag.rsplit("}", 1)[-1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--boundary-svg", type=Path)
    args = parser.parse_args()
    root = ET.parse(args.source).getroot()
    view_box = [float(value) for value in root.attrib["viewBox"].split()]
    width, height = round(view_box[2]), round(view_box[3])
    polygons = {"land": [], "water": []}
    for group in root:
        if local_name(group.tag) != "g":
            continue
        fill = group.attrib.get("fill", "").lower()
        kind = "land" if fill == "#e9e2cf" else "water" if fill == "#c9dce4" else None
        if not kind:
            continue
        for element in group:
            if local_name(element.tag) != "path":
                continue
            ring = parse_path(element.attrib.get("d", ""))
            if len(ring) >= 4:
                polygons[kind].append([ring])
    features = [{
        "type": "Feature",
        "properties": {"id": "ocean", "kind": "ocean", "priority": 0},
        "geometry": {"type": "Polygon", "coordinates": [
            [[0, 0], [width, 0], [width, height], [0, height], [0, 0]],
        ]},
    }]
    for feature_id, kind, priority in (("land", "land", 10),
                                        ("inland-water", "water", 20)):
        if polygons[kind]:
            features.append({
                "type": "Feature",
                "properties": {"id": feature_id, "kind": kind, "priority": priority},
                "geometry": {"type": "MultiPolygon", "coordinates": polygons[kind]},
            })
    document = {
        "type": "FeatureCollection",
        "metadata": {"format": "wc2-map-domains", "version": 1,
                     "width": width, "height": height, "wrapX": True,
                     "coverage": "priority", "source": args.source.name},
        "features": features,
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(document, separators=(",", ":")), encoding="utf-8")
    if args.boundary_svg:
        paths = []
        for kind in ("land", "water"):
            for polygon in polygons[kind]:
                ring = polygon[0]
                data = " ".join(
                    f"{'M' if index == 0 else 'L'}{point[0]:.3f},{point[1]:.3f}"
                    for index, point in enumerate(ring)
                )
                paths.append(f'<path d="{data} Z"/>')
        svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{width * 2}" '
               f'height="{height * 2}" viewBox="0 0 {width} {height}">\n'
               '  <g fill="none" stroke="#ffffff" stroke-width="1.5" '
               f'stroke-linejoin="round" stroke-linecap="round">{" ".join(paths)}</g>\n'
               '</svg>')
        args.boundary_svg.parent.mkdir(parents=True, exist_ok=True)
        args.boundary_svg.write_text(svg, encoding="utf-8")


if __name__ == "__main__":
    main()

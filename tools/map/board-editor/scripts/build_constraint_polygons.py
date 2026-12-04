#!/usr/bin/env python3
"""Polygonize an SVG line guide inside one map-domain kind."""

import argparse
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path

from shapely import make_valid
from shapely.geometry import LineString, Point, mapping, shape
from shapely.ops import nearest_points, polygonize, unary_union
from shapely.strtree import STRtree


TOKEN_RE = re.compile(r"[MLZ]|-?(?:\d+\.?\d*|\.\d+)(?:e[-+]?\d+)?", re.I)


def svg_lines(path):
    root = ET.parse(path).getroot()
    lines = []
    for element in root.iter():
        if not element.tag.endswith("path") or not element.get("d"):
            continue
        tokens = TOKEN_RE.findall(element.get("d"))
        points = []
        command = None
        index = 0
        while index < len(tokens):
            token = tokens[index]
            if token.upper() in {"M", "L", "Z"}:
                command = token.upper()
                index += 1
                continue
            if command not in {"M", "L"} or index + 1 >= len(tokens):
                index += 1
                continue
            points.append((float(tokens[index]), float(tokens[index + 1])))
            index += 2
            if command == "M":
                command = "L"
        if len(points) >= 2:
            lines.append(LineString(points))
    return lines


def polygon_parts(geometry):
    if geometry.geom_type == "Polygon":
        return [geometry]
    if hasattr(geometry, "geoms"):
        return [polygon for item in geometry.geoms for polygon in polygon_parts(item)]
    return []


def line_parts(geometry):
    if geometry.geom_type in {"LineString", "LinearRing"}:
        return [LineString(geometry.coords)]
    if hasattr(geometry, "geoms"):
        return [line for item in geometry.geoms for line in line_parts(item)]
    return []


def snap_dangling_endpoints(lines, boundary, tolerance):
    """Snap visually joined guide endpoints before polygonizing the network."""
    segments = line_parts(unary_union(lines))
    if not segments or tolerance <= 0:
        return segments, 0
    index = STRtree(segments)
    snapped = 0
    result = []
    for segment_index, segment in enumerate(segments):
        coordinates = list(segment.coords)
        for coordinate_index in (0, len(coordinates) - 1):
            point = Point(coordinates[coordinate_index])
            best_point = None
            best_distance = tolerance

            boundary_distance = point.distance(boundary)
            connected = boundary_distance <= 1e-9
            candidates = []
            for candidate_index in index.query(point.buffer(tolerance)):
                candidate_index = int(candidate_index)
                if candidate_index == segment_index:
                    continue
                candidate = segments[candidate_index]
                distance = point.distance(candidate)
                if distance <= 1e-9:
                    connected = True
                    break
                candidates.append((candidate, distance))
            if connected:
                continue

            if boundary_distance <= best_distance:
                best_point = nearest_points(point, boundary)[1]
                best_distance = boundary_distance

            for candidate, distance in candidates:
                if distance <= best_distance:
                    best_point = nearest_points(point, candidate)[1]
                    best_distance = distance

            if best_point is not None:
                coordinates[coordinate_index] = (best_point.x, best_point.y)
                snapped += 1
        result.append(LineString(coordinates))
    return result, snapped


def domain_polygons(path, kind):
    document = json.loads(path.read_text(encoding="utf-8"))
    geometries = [make_valid(shape(feature["geometry"])) for feature in document.get("features", [])
                  if feature.get("properties", {}).get("kind") == kind]
    if not geometries:
        raise ValueError(f"domain kind '{kind}' was not found")
    return [polygon for geometry in geometries for polygon in polygon_parts(geometry)]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--guide", type=Path, required=True)
    parser.add_argument("--domains", type=Path, required=True)
    parser.add_argument("--kind", default="land")
    parser.add_argument("--snap-tolerance", type=float, default=0.75)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()

    domains = domain_polygons(args.domains, args.kind)
    lines = svg_lines(args.guide)
    line_index = STRtree(lines)
    faces = []
    snapped_endpoint_count = 0
    for domain_index, domain in enumerate(domains):
        candidates = [lines[index] for index in line_index.query(domain)]
        clipped_lines = [line.intersection(domain) for line in candidates]
        clipped_lines = [line for line in clipped_lines if not line.is_empty]
        snapped_lines, snapped = snap_dangling_endpoints(
            clipped_lines, domain.boundary, args.snap_tolerance)
        snapped_endpoint_count += snapped
        linework = unary_union([domain.boundary, *snapped_lines])
        faces.extend(polygon for polygon in polygonize(linework)
                     if not polygon.is_empty and domain.covers(polygon.representative_point()))
        if domain_index and domain_index % 250 == 0:
            print(f"processed {domain_index}/{len(domains)} domain polygons", flush=True)
    output = {
        "type": "FeatureCollection",
        "metadata": {
            "format": "wc2-constraint-polygons",
            "version": 1,
            "source": args.guide.name,
            "domainKind": args.kind,
        },
        "features": [{
            "type": "Feature",
            "properties": {"id": index, "domainKind": args.kind},
            "geometry": mapping(polygon),
        } for index, polygon in enumerate(faces)],
    }
    args.output.write_text(json.dumps(output, separators=(",", ":")), encoding="utf-8")
    print(f"wrote {len(faces)} constraint polygons to {args.output}")
    print(f"snapped {snapped_endpoint_count} dangling guide endpoints")


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Extract closed coastline rings from one or more OpenStreetMap XML files."""

import argparse
import json
import xml.etree.ElementTree as ET
from pathlib import Path


def read_coastline_ways(paths):
    nodes = {}
    ways = {}
    for path in paths:
        root = ET.parse(path).getroot()
        for node in root.findall("node"):
            nodes[node.attrib["id"]] = (
                float(node.attrib["lon"]), float(node.attrib["lat"])
            )
        for way in root.findall("way"):
            tags = {tag.attrib["k"]: tag.attrib["v"] for tag in way.findall("tag")}
            if tags.get("natural") == "coastline":
                ways[way.attrib["id"]] = [nd.attrib["ref"] for nd in way.findall("nd")]
    return nodes, list(ways.values())


def stitch_rings(ways):
    chains = [way[:] for way in ways if len(way) >= 2]
    rings = []
    open_chains = []
    while chains:
        chain = chains.pop()
        changed = True
        while chain[0] != chain[-1] and changed:
            changed = False
            for index, candidate in enumerate(chains):
                if chain[-1] == candidate[0]:
                    chain.extend(candidate[1:])
                elif chain[-1] == candidate[-1]:
                    chain.extend(reversed(candidate[:-1]))
                elif chain[0] == candidate[-1]:
                    chain = candidate[:-1] + chain
                elif chain[0] == candidate[0]:
                    chain = list(reversed(candidate[1:])) + chain
                else:
                    continue
                chains.pop(index)
                changed = True
                break
        if chain[0] == chain[-1]:
            rings.append(chain)
        else:
            open_chains.append(chain)
    return rings, open_chains


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("inputs", nargs="+", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--name", required=True)
    args = parser.parse_args()

    nodes, ways = read_coastline_ways(args.inputs)
    rings, open_chains = stitch_rings(ways)
    coordinates = []
    for ring in rings:
        if all(node_id in nodes for node_id in ring):
            coordinates.append([[list(nodes[node_id]) for node_id in ring]])
    if not coordinates:
        raise ValueError("no closed coastline rings found")

    feature_collection = {
        "type": "FeatureCollection",
        "attribution": "OpenStreetMap contributors, ODbL 1.0",
        "features": [{
            "type": "Feature",
            "properties": {"name": args.name},
            "geometry": {"type": "MultiPolygon", "coordinates": coordinates},
        }],
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(
        json.dumps(feature_collection, ensure_ascii=True, separators=(",", ":")),
        encoding="utf-8",
    )
    print(
        f"{args.name}: {len(coordinates)} closed coastline rings, "
        f"{len(open_chains)} open chains"
    )
    for chain in open_chains:
        if chain[0] in nodes and chain[-1] in nodes:
            print(f"  open endpoints: {nodes[chain[0]]} -> {nodes[chain[-1]]}")


if __name__ == "__main__":
    main()

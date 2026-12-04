#!/usr/bin/env python3
"""Extract one top-level SVG group while preserving the source coordinate space."""

from __future__ import annotations

import argparse
import copy
import xml.etree.ElementTree as ET
from pathlib import Path


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--group", type=int, required=True,
                        help="Zero-based index among top-level <g> elements")
    args = parser.parse_args()

    tree = ET.parse(args.source)
    root = tree.getroot()
    namespace = root.tag.partition("}")[0].lstrip("{")
    group_tag = f"{{{namespace}}}g" if namespace else "g"
    groups = [child for child in root if child.tag == group_tag]
    if not 0 <= args.group < len(groups):
        raise SystemExit(f"group {args.group} is out of range (found {len(groups)})")

    attributes = {key: value for key, value in root.attrib.items()
                  if key in {"width", "height", "viewBox", "preserveAspectRatio"}}
    output_root = ET.Element(root.tag, attributes)
    output_root.append(copy.deepcopy(groups[args.group]))
    ET.register_namespace("", namespace)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(output_root).write(args.output, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    main()

"""Create a transparent-water SVG base for dynamic sea/lake/river rendering."""
import argparse
from pathlib import Path
import xml.etree.ElementTree as ET
from copy import deepcopy


def prepare(source, output):
    ET.register_namespace('', 'http://www.w3.org/2000/svg')
    tree = ET.parse(source)
    root = tree.getroot()
    ocean = [e for e in root if e.tag.rsplit('}', 1)[-1] == 'rect'
             and e.get('fill', '').lower() == '#c9dce4']
    rivers = [e for e in root if e.tag.rsplit('}', 1)[-1] == 'g'
              and e.get('fill') == 'none' and e.get('stroke', '').lower() == '#91b9c8']
    if len(ocean) != 1 or len(rivers) != 1:
        raise ValueError('Expected one ocean backing and one independent river group')
    river_count = len(rivers[0])
    for element in ocean + rivers:
        root.remove(element)
    lakes = [e for e in root if e.tag.rsplit('}', 1)[-1] == 'g' and e.get('fill', '').lower() == '#c9dce4']
    land = [e for e in root if e.tag.rsplit('}', 1)[-1] == 'g' and e.get('fill', '').lower() == '#e9e2cf']
    if lakes:
        bounds = [float(value) for value in root.get('viewBox', '').replace(',', ' ').split()]
        if len(bounds) != 4 or not land:
            raise ValueError('Expected a viewBox and land fill groups for lake cutouts')
        ns = '{http://www.w3.org/2000/svg}'
        defs = ET.Element(ns + 'defs')
        mask = ET.SubElement(defs, ns + 'mask', {
            'id': 'wc2-dynamic-water-cutout', 'maskUnits': 'userSpaceOnUse', 'maskContentUnits': 'userSpaceOnUse',
            'mask-type': 'luminance', 'style': 'mask-type:luminance',
            **dict(zip(('x', 'y', 'width', 'height'), map(str, bounds)))})
        ET.SubElement(mask, ns + 'rect', {key: mask.get(key) for key in ('x', 'y', 'width', 'height')} | {'fill': 'white'})
        for group in lakes:
            cutout = deepcopy(group)
            for node in cutout.iter():
                node.attrib.pop('id', None)
                node.set('fill', 'black')
                node.set('stroke', 'none')
            mask.append(cutout)
            group.set('fill', 'none')
            group.set('data-wc2-role', 'water')
        root.insert(0, defs)
        for group in land:
            group.set('mask', 'url(#wc2-dynamic-water-cutout)')
    root.set('data-wc2-appearance', 'geography-neutral')
    output.parent.mkdir(parents=True, exist_ok=True)
    tree.write(output, encoding='utf-8', xml_declaration=True)
    print(f'{output}: removed ocean color and {river_count} river paths; cut out {sum(map(len, lakes))} lake paths; kept outlines')


if __name__ == '__main__':
    maps = Path(__file__).resolve().parents[3] / 'WC2/assets/maps'
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, default=maps / 'world-gameplay-background-rivers-v24.svg')
    parser.add_argument('--output', type=Path, default=maps / 'world-gameplay-background-dynamic.svg')
    args = parser.parse_args()
    if args.source.resolve() == args.output.resolve():
        parser.error('Output must be a separate base variant')
    prepare(args.source, args.output)

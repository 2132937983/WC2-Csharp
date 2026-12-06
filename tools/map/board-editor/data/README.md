# Map source extracts

`island-coastlines.geojson` contains coastline geometry derived from
OpenStreetMap data. Copyright OpenStreetMap contributors, available under the
Open Data Commons Open Database License (ODbL) 1.0:

https://www.openstreetmap.org/copyright

The checked-in file is a minimal extract used to replace tiny island outlines
that are too coarse in Natural Earth 1:10m data. Raw `.osm` downloads are kept
outside version control and can be converted with `extract_osm_coastlines.py`.

The other island groups are minimal extracts from GSHHG 2.3.7 by Paul Wessel
and Walter H. F. Smith. GSHHG is distributed under the GNU Lesser General
Public License; the raw global SHP is not checked in. Region extracts can be
rebuilt with `extract_shp_region.py`.

`generate_world_map_preview.py --domain-geojson` writes the transformed land and inland-water
polygons together with a world-sized ocean base polygon. The coverage is applied in ascending
`priority` order. `--domain-layer-svg` writes the matching display-only domain outlines.

For an existing generated map, `extract_domains_from_svg.py` can bootstrap both files from the
closed land and water groups in `world-gameplay-background.svg`.

River layer v24 adds Natural Earth `Loire`, `Rhone`, `Rosetta Branch` and
`Damietta Branch` records (8 additional paths, 282 total). The Nile trunk ends
near Cairo; the two named delta branches connect it to the Mediterranean.
All 274 previous river paths retain their coordinates. The editor's updated
base is `world-gameplay-background-rivers-v24.svg`; the original background SVG
is retained for existing content-hashed game maps and saves. The same additions
are included in the independent river layer and the PNG previews. Coastlines,
island scaling, domain polygons and national boundaries are unchanged.

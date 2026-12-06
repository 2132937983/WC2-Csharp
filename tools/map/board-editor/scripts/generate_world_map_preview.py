#!/usr/bin/env python3
"""Generate a gameplay-projection world map preview from Natural Earth SHP files."""

import argparse
import json
import math
import struct
import unicodedata
from pathlib import Path

from PIL import Image, ImageDraw


WIDTH = 9600
HEIGHT = 5120
PADDING = 0
SVG_INTRINSIC_SCALE = 2
VERTICAL_PROJECTION_SCALE = 0.65

# Editable gameplay-warp parameters.
EUROPE_SCALE = 1.04
SUB_SAHARAN_AFRICA_SCALE = 1
MEDITERRANEAN_HEIGHT_SCALE = 1.1
NORTHERN_HEIGHT_SCALE = 1.11
ARCTIC_HEIGHT_SCALE = 0.72
ANTARCTIC_HEIGHT_SCALE = 0.88
SPAIN_URAL_WIDTH_SCALE = 1.13
PACIFIC_EDGE_LONGITUDE = 130.0
PACIFIC_WIDTH_SCALE = 1.00

# Island adjustment fields:
# (center longitude, center latitude, match radius in degrees, size scale,
#  longitude shift in degrees, latitude shift in degrees, label)
# Match radius selects island polygons. Size scale enlarges each selected
# polygon around its own center. Negative latitude shift moves it south.
ISLAND_EMPHASIS = (
    (-157.5, 20.8, 3.0, 2.20, 0.0, 0.0, "Hawaii"),
    (-177.35, 28.2, 1.3, 45.00, 0.0, 0.0, "Midway"),
    (141.32, 24.78, 1.0, 10.00, 0.0, 0.0, "Iwo Jima"),
    (145.2, 16.5, 5.5, 3.20, 0.0, 0.0, "Mariana Islands"),
    (127.7, 26.3, 1.2, 2.10, 0.0, 0.0, "Okinawa"),
    (160.0, -9.0, 7.5, 1.25, 0.0, 0.0, "Solomon Islands"),
    (14.4, 35.9, 0.8, 2.80, 0.0, -0.2, "Malta"),
    (25.1, 35.2, 2.2, 1.75, 0.0, -0.1, "Crete"),
    (33.2, 35.1, 1.8, 1.55, 0.0, 0.0, "Cyprus"),
    (8.95, 42.15, 1.2, 1.00, 0.0, 0.1, "Corsica"),
    (9.00, 40.00, 1.6, 1.00, 0.0, -0.1, "Sardinia"),
)

ISLAND_REPLACEMENT_FILES = {
    "Hawaii": "hawaii.geojson",
    "Midway": "midway.geojson",
    "Iwo Jima": "iwo-jima.geojson",
    "Mariana Islands": "mariana-islands.geojson",
    "Okinawa": "okinawa.geojson",
    "Solomon Islands": "solomon-islands.geojson",
}
GROUP_SCALE_ISLANDS = frozenset({
    "Midway",
    "Iwo Jima",
    "Okinawa",
    "Malta",
})

# Scale island centers around the group anchor independently from the island
# outlines. This leaves room between enlarged islands without spreading the
# whole archipelago by the full outline scale.
ISLAND_POSITION_SCALES = {
    "Hawaii": 1.80,
}

# The anchor must lie inside the target closed land polygon.
# (anchor longitude, anchor latitude, size scale, longitude shift,
#  latitude shift, label)
LANDMASS_ADJUSTMENTS = (
    (-42.0, 72.0, 0.60, 0.0, 0.0, "Greenland"),
)

LAKE_NAMES = {
    "north aral sea", "south aral sea", "lake baikal",
    "lake superior", "lake michigan", "lake huron", "lake erie", "lake ontario",
    "great bear lake", "great slave lake", "lake winnipeg",
    "lake victoria", "lake tanganyika", "lake malawi", "lake nyasa",
    "lake chad", "lake turkana", "titicaca", "nicaragua",
    "lake ladoga", "lake onega", "lake balkhash", "issyk-kul", "tonle sap",
    "lake peipsi-pihkva", "lake peipus", "peipus", "lake pskov", "pihkva",
    "pihkva jarv", "pskovskoe ozero",
    "poyang", "poyang hu", "poyang lake", "po hu", "dongting", "dongting hu",
    "tai", "tai hu", "hongze hu", "hongze lake", "chao", "chao hu",
    "biwa", "biwa ko",
}

RIVER_NAMES = {
    "nile", "white nile", "blue nile", "congo", "lualaba", "niger",
    "zambezi", "orange", "amazon", "parana", "parana river",
    "orinoco", "mississippi", "missouri", "st. lawrence", "mackenzie", "yukon",
    "volga", "don", "danube", "rhine", "rhein", "nederrijn", "lek", "waal",
    "ijssel", "dnieper", "yangtze", "jinsha",
    "seine", "marne", "meuse", "maas", "loire", "rhone", "po", "vistula", "oder",
    # The Nile trunk ends at Cairo; its Mediterranean distributaries have
    # separate feature names in Natural Earth and must be included explicitly.
    "rosetta branch", "damietta branch",
    "ebro", "douro", "duero", "tagus", "tajo", "tejo", "guadiana",
    "guadalquivir",
    "yalu", "han", "namhan",
    "yellow", "pearl", "amur", "ganges", "brahmaputra", "yarlung", "indus",
    "mekong", "irrawaddy", "salween", "chao phraya", "tigris", "euphrates",
    "shatt al-arab", "thames",
    "ob", "yenisey", "lena",
}

# Natural Earth splits the Waal into two records but omits the short channel
# joining their adjacent endpoints west of Dordrecht.
SUPPLEMENTAL_RIVER_PARTS = (
    ((4.676, 51.719), (4.403, 51.708)),
    # Natural Earth stops the Tigris just short of the Euphrates/Shatt al-Arab
    # confluence, leaving a visible gap at the combined river mouth.
    ((47.433984375, 31.018817449994117), (47.468505859375, 30.96845123905662)),
    # Major artificial waterways are absent from Natural Earth's river data.
    # Slightly simplified centerlines keep them readable at world-map scale.
    (
        (32.305, 31.265),  # Port Said
        (32.323, 31.080),
        (32.310, 30.585),  # Great Bitter Lake
        (32.430, 30.240),
        (32.550, 29.970),  # Suez
    ),
    (
        (-79.918, 9.355),  # Colon
        (-79.870, 9.220),
        (-79.805, 9.120),  # Gatun Lake
        (-79.690, 9.080),
        (-79.585, 8.995),
        (-79.550, 8.940),  # Panama City
    ),
)

# Keep the Bosphorus legible at world-map scale. Natural Earth's coastline
# leaves the channel too narrow after rasterization and gameplay projection.
SUPPLEMENTAL_INLAND_WATER_PARTS = (
    (
        (28.94, 41.23),
        (29.02, 41.20),
        (29.08, 41.12),
        (29.10, 41.03),
        (29.09, 40.94),
        (29.07, 40.86),
        (28.95, 40.86),
        (28.94, 40.94),
        (28.98, 41.03),
        (28.97, 41.12),
        (28.91, 41.19),
        (28.94, 41.23),
    ),
)


def read_dbf(path):
    data = path.read_bytes()
    record_count = int.from_bytes(data[4:8], "little")
    header_length = int.from_bytes(data[8:10], "little")
    record_length = int.from_bytes(data[10:12], "little")
    fields = []
    offset = 32
    field_offset = 1
    while offset < header_length and data[offset] != 0x0D:
        name = data[offset:offset + 11].split(b"\0", 1)[0].decode("ascii")
        length = data[offset + 16]
        fields.append((name, field_offset, length))
        field_offset += length
        offset += 32
    records = []
    for index in range(record_count):
        start = header_length + index * record_length
        row = data[start:start + record_length]
        records.append({
            name: row[position:position + length].decode("utf-8").strip(" \0")
            for name, position, length in fields
        })
    return records


def read_shape_features(path):
    """Read polygon/polyline parts from a SHP using only the Python stdlib."""
    records = read_dbf(path.with_suffix(".dbf")) if path.with_suffix(".dbf").exists() else []
    features = []
    with path.open("rb") as shp:
        shp.seek(100)
        record_index = 0
        while True:
            header = shp.read(8)
            if len(header) != 8:
                break
            _, length_words = struct.unpack(">2i", header)
            content = shp.read(length_words * 2)
            if len(content) < 44:
                record_index += 1
                continue
            shape_type = struct.unpack_from("<i", content, 0)[0]
            if shape_type not in (3, 5):
                record_index += 1
                continue
            part_count, point_count = struct.unpack_from("<2i", content, 36)
            offsets = list(struct.unpack_from(f"<{part_count}i", content, 44))
            point_offset = 44 + part_count * 4
            points = [
                struct.unpack_from("<2d", content, point_offset + index * 16)
                for index in range(point_count)
            ]
            offsets.append(point_count)
            feature_parts = []
            for index in range(part_count):
                part = points[offsets[index]:offsets[index + 1]]
                if len(part) >= 2:
                    feature_parts.append(part)
            record = records[record_index] if record_index < len(records) else {}
            features.append((record, feature_parts))
            record_index += 1
    return features


def read_shapes(path):
    return [part for _, parts in read_shape_features(path) for part in parts]


def read_geojson_polygons(path):
    document = json.loads(path.read_text(encoding="utf-8"))
    parts = []
    for feature in document.get("features", []):
        geometry = feature.get("geometry", {})
        coordinates = geometry.get("coordinates", [])
        if geometry.get("type") == "Polygon":
            polygons = [coordinates]
        elif geometry.get("type") == "MultiPolygon":
            polygons = coordinates
        else:
            continue
        for polygon in polygons:
            if polygon and len(polygon[0]) >= 3:
                parts.append([tuple(point[:2]) for point in polygon[0]])
    return parts


def replace_island_geometries(parts):
    replacement_labels = set(ISLAND_REPLACEMENT_FILES)
    retained = []
    for part in parts:
        emphasis_index = island_emphasis_index(part)
        if (emphasis_index is None or
                ISLAND_EMPHASIS[emphasis_index][6] not in replacement_labels):
            retained.append(part)

    data_directory = Path(__file__).parent.parent / "data" / "island-coastlines"
    for label, filename in ISLAND_REPLACEMENT_FILES.items():
        replacement_parts = read_geojson_polygons(data_directory / filename)
        if not replacement_parts:
            raise ValueError(f"no island coastline polygons found for {label}")
        retained.extend(replacement_parts)
    return retained


def read_boundary_shapes(path, worldview="CN"):
    field = f"FCLASS_{worldview.upper()}"
    visible_classes = {
        "International boundary (verify)", "International boundary",
        "Disputed (please verify)", "Indefinite (please verify)",
        "Line of control (please verify)", "Chinese claim", "Claim boundary",
    }
    parts = []
    for record, feature_parts in read_shape_features(path):
        worldview_classification = record.get(field, "")
        if worldview_classification == "Unrecognized":
            continue
        classification = worldview_classification or record.get("FEATURECLA", "")
        if classification in visible_classes:
            parts.extend(feature_parts)
    return parts


def normalized_feature_names(record):
    def normalize(value):
        decomposed = unicodedata.normalize("NFKD", value.strip().lower())
        return "".join(character for character in decomposed
                       if not unicodedata.combining(character))

    return {
        normalize(record.get(field, ""))
        for field in ("name", "name_en", "name_alt")
        if record.get(field, "").strip()
    }


def read_named_shapes(path, names):
    parts = []
    for record, feature_parts in read_shape_features(path):
        if normalized_feature_names(record) & names:
            parts.extend(feature_parts)
    return parts


def read_caspian_shapes(path):
    parts = []
    for part in read_shapes(path):
        west = min(x for x, _ in part)
        east = max(x for x, _ in part)
        south = min(y for _, y in part)
        north = max(y for _, y in part)
        if (west > 45.0 and east < 56.0 and south > 35.0 and north < 49.0 and
                point_in_polygon((51.0, 42.0), part)):
            parts.append(part)
    if not parts:
        raise ValueError(f"Caspian Sea polygon not found in {path}")
    return parts


def smoothstep(edge0, edge1, value):
    if edge0 == edge1:
        return float(value >= edge1)
    value = max(0.0, min(1.0, (value - edge0) / (edge1 - edge0)))
    return value * value * (3.0 - 2.0 * value)


def point_in_polygon(point, polygon):
    x, y = point
    inside = False
    previous_x, previous_y = polygon[-1]
    for current_x, current_y in polygon:
        if (current_y > y) != (previous_y > y):
            intersection_x = (
                (previous_x - current_x) * (y - current_y)
                / (previous_y - current_y) + current_x
            )
            if x < intersection_x:
                inside = not inside
        previous_x, previous_y = current_x, current_y
    return inside


def adjust_landmass(part):
    for lon, lat, scale, shift_lon, shift_lat, _ in LANDMASS_ADJUSTMENTS:
        if point_in_polygon((lon, lat), part):
            return [
                (
                    lon + ((x - lon + 180.0) % 360.0 - 180.0) * scale + shift_lon,
                    lat + (y - lat) * scale + shift_lat,
                )
                for x, y in part
            ]
    return part


def island_emphasis_index(part):
    west = min(point[0] for point in part)
    east = max(point[0] for point in part)
    south = min(point[1] for point in part)
    north = max(point[1] for point in part)
    center_lon = (west + east) * 0.5
    center_lat = (south + north) * 0.5
    for index, (lon, lat, radius, _, _, _, _) in enumerate(ISLAND_EMPHASIS):
        wrapped_delta = (center_lon - lon + 180.0) % 360.0 - 180.0
        distance = math.hypot(wrapped_delta * math.cos(math.radians(lat)), center_lat - lat)
        if distance <= radius and east - west < radius * 2.0 and north - south < radius * 2.0:
            return index
    return None


def emphasize_islands(parts):
    groups = {}
    for part_index, part in enumerate(parts):
        emphasis_index = island_emphasis_index(part)
        if emphasis_index is not None:
            groups.setdefault(emphasis_index, []).append(part_index)
    emphasized = list(parts)
    for emphasis_index, part_indices in groups.items():
        target_lon, target_lat, radius, scale, shift_lon, shift_lat, label = \
            ISLAND_EMPHASIS[emphasis_index]
        if label in GROUP_SCALE_ISLANDS:
            for part_index in part_indices:
                part = parts[part_index]
                emphasized[part_index] = [
                    (
                        target_lon + ((x - target_lon + 180.0) % 360.0 - 180.0)
                        * scale + shift_lon,
                        target_lat + (y - target_lat) * scale + shift_lat,
                    )
                    for x, y in part
                ]
            continue
        for part_index in part_indices:
            part = parts[part_index]
            center_lon = (min(x for x, _ in part) + max(x for x, _ in part)) * 0.5
            center_lat = (min(y for _, y in part) + max(y for _, y in part)) * 0.5
            position_scale = ISLAND_POSITION_SCALES.get(label, 1.0)
            center_delta_lon = (center_lon - target_lon + 180.0) % 360.0 - 180.0
            positioned_center_lon = target_lon + center_delta_lon * position_scale + shift_lon
            positioned_center_lat = target_lat + (center_lat - target_lat) * position_scale + shift_lat
            emphasized[part_index] = [
                (
                    positioned_center_lon +
                    ((x - center_lon + 180.0) % 360.0 - 180.0) * scale,
                    positioned_center_lat + (y - center_lat) * scale,
                )
                for x, y in parts[part_index]
            ]
    return emphasized


def gameplay_warp(lon, lat):
    # Europe: a small local enlargement on top of the non-Pacific expansion.
    europe_lon = smoothstep(-18.0, -8.0, lon) * (1.0 - smoothstep(42.0, 52.0, lon))
    europe_lat = smoothstep(32.0, 39.0, lat) * (1.0 - smoothstep(69.0, 76.0, lat))
    europe_weight = europe_lon * europe_lat
    europe_amount = EUROPE_SCALE - 1.0
    lon += (lon - 15.0) * europe_amount * europe_weight
    lat += (lat - 52.0) * europe_amount * europe_weight

    # Add north/south room around the Mediterranean without widening it.
    mediterranean_lon = smoothstep(-12.0, -5.0, lon) * (1.0 - smoothstep(38.0, 45.0, lon))
    mediterranean_lat = smoothstep(27.0, 31.0, lat) * (1.0 - smoothstep(45.0, 49.0, lat))
    mediterranean_weight = mediterranean_lon * mediterranean_lat
    lat += (lat - 37.5) * (MEDITERRANEAN_HEIGHT_SCALE - 1.0) * mediterranean_weight

    # Widen the Spain-to-Urals longitude band and push both neighboring sides
    # outward. The world canvas grows instead of redistributing the width.
    spain_ural_west = -10.0
    spain_ural_east = 60.0
    spain_ural_center = (spain_ural_west + spain_ural_east) * 0.5
    added_half_width = (
        (spain_ural_east - spain_ural_west) * (SPAIN_URAL_WIDTH_SCALE - 1.0) * 0.5
    )
    if lon < spain_ural_west:
        lon -= added_half_width
    elif lon > spain_ural_east:
        lon += added_half_width
    else:
        lon = spain_ural_center + (lon - spain_ural_center) * SPAIN_URAL_WIDTH_SCALE

    # Reduce polar map space without changing the scale of the inhabited
    # northern and southern mid-latitudes.
    arctic_boundary = 72.0
    antarctic_boundary = -60.0
    if lat > arctic_boundary:
        lat = arctic_boundary + (lat - arctic_boundary) * ARCTIC_HEIGHT_SCALE
    elif lat < antarctic_boundary:
        lat = antarctic_boundary + (lat - antarctic_boundary) * ANTARCTIC_HEIGHT_SCALE

    # Enlarge everything north of Egypt's southern boundary. The south stays
    # unchanged and the North Pole moves upward, growing the world canvas.
    north_boundary = 22.0
    if lat >= north_boundary:
        lat = north_boundary + (lat - north_boundary) * NORTHERN_HEIGHT_SCALE

    # Preserve North Africa. Compression fades in between 15N and 5N.
    africa_lon = smoothstep(-25.0, -15.0, lon) * (1.0 - smoothstep(52.0, 62.0, lon))
    africa_north = 1.0 - smoothstep(5.0, 15.0, lat)
    africa_south = smoothstep(-42.0, -32.0, lat)
    africa_weight = africa_lon * africa_north * africa_south
    africa_amount = 1.0 - SUB_SAHARAN_AFRICA_SCALE
    lon += (20.0 - lon) * africa_amount * africa_weight
    lat += (-12.0 - lat) * africa_amount * africa_weight

    # Compress the deep Pacific around the date line while keeping +/-180
    # coincident. The recovered width is distributed across other longitudes.
    pacific_edge = PACIFIC_EDGE_LONGITUDE
    pacific_scale = PACIFIC_WIDTH_SCALE
    outside_edge = 180.0 - (180.0 - pacific_edge) * pacific_scale
    outside_scale = outside_edge / pacific_edge
    if lon >= pacific_edge:
        lon = 180.0 + (lon - 180.0) * pacific_scale
    elif lon <= -pacific_edge:
        lon = -180.0 + (lon + 180.0) * pacific_scale
    else:
        lon *= outside_scale
    return lon, lat


def natural_earth_projection(lon, lat):
    longitude = math.radians(lon)
    latitude = math.radians(lat)
    latitude2 = latitude * latitude
    # A constant longitude scale gives every latitude the same world width.
    # Unlike the original Natural Earth x formula, +/-180 degrees therefore
    # meet at straight vertical edges and can be wrapped by the game runtime.
    x = (0.8707 * 0.84719) * longitude
    y = latitude * (
        1.007226 + latitude2 * (0.015085 + latitude2 * (-0.044475 + 0.028874 * latitude2))
    )
    return x, -y * VERTICAL_PROJECTION_SCALE


def project_parts(parts, apply_gameplay_warp=True, apply_landmass_adjustments=False,
                  apply_island_emphasis=False):
    projected = []
    source_parts = parts
    if apply_gameplay_warp and apply_landmass_adjustments:
        source_parts = [adjust_landmass(part) for part in source_parts]
    if apply_gameplay_warp and apply_island_emphasis:
        source_parts = emphasize_islands(source_parts)
    for source in source_parts:
        projected_part = [
            natural_earth_projection(*(gameplay_warp(*point) if apply_gameplay_warp else point))
            for point in source
        ]
        projected.append(projected_part)
        if apply_gameplay_warp:
            west, _, east, _ = projected_world_bounds(True)
            world_width = east - west
            if min(point[0] for point in projected_part) < west:
                projected.append([(x + world_width, y) for x, y in projected_part])
            if max(point[0] for point in projected_part) > east:
                projected.append([(x - world_width, y) for x, y in projected_part])
    return projected


def simplify_parts(parts, tolerance):
    if tolerance <= 0:
        return parts
    simplified = []
    tolerance2 = tolerance * tolerance
    for part in parts:
        if len(part) <= 12:
            simplified.append(part)
            continue
        kept = [part[0]]
        for point in part[1:-1]:
            dx = point[0] - kept[-1][0]
            dy = point[1] - kept[-1][1]
            if dx * dx + dy * dy >= tolerance2:
                kept.append(point)
        kept.append(part[-1])
        simplified.append(kept)
    return simplified


def svg_path(part, bounds, canvas_width, canvas_height):
    min_x, min_y, max_x, max_y = bounds
    scale_x = (canvas_width - PADDING * 2) / (max_x - min_x)
    scale_y = (canvas_height - PADDING * 2) / (max_y - min_y)
    commands = []
    for index, (x, y) in enumerate(part):
        screen_x = PADDING + (x - min_x) * scale_x
        screen_y = PADDING + (y - min_y) * scale_y
        commands.append(f"{'M' if index == 0 else 'L'}{screen_x:.2f},{screen_y:.2f}")
    return " ".join(commands)


def projected_world_bounds(apply_gameplay_warp):
    transform = gameplay_warp if apply_gameplay_warp else lambda lon, lat: (lon, lat)
    west = natural_earth_projection(*transform(-180.0, 0.0))[0]
    east = natural_earth_projection(*transform(180.0, 0.0))[0]
    north = natural_earth_projection(*transform(0.0, 90.0))[1]
    south = natural_earth_projection(*transform(0.0, -90.0))[1]
    return west, north, east, south


def write_svg(land_parts, border_parts, output, apply_gameplay_warp=True,
              water_parts=(), river_parts=()):
    # Crop to the actual projected world, not the land-data bounding box. This
    # puts both antimeridians exactly on the SVG edges for horizontal wrapping.
    base_bounds = projected_world_bounds(False)
    bounds = projected_world_bounds(apply_gameplay_warp)
    base_width = base_bounds[2] - base_bounds[0]
    base_height = base_bounds[3] - base_bounds[1]
    world_width = bounds[2] - bounds[0]
    world_height = bounds[3] - bounds[1]
    canvas_width = round(WIDTH * world_width / base_width)
    canvas_height = round(HEIGHT * world_height / base_height)
    land_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)} Z"/>'
        for part in land_parts
    )
    border_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)}"/>'
        for part in border_parts
    )
    water_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)} Z"/>'
        for part in water_parts
    )
    river_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)}"/>'
        for part in river_parts
    )
    intrinsic_width = canvas_width * SVG_INTRINSIC_SCALE
    intrinsic_height = canvas_height * SVG_INTRINSIC_SCALE
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" width="{intrinsic_width}" height="{intrinsic_height}" viewBox="0 0 {canvas_width} {canvas_height}">
  <rect width="100%" height="100%" fill="#c9dce4"/>
  <g fill="#e9e2cf" stroke="#756f61" stroke-width="1.15" stroke-linejoin="round">{land_paths}</g>
  <g fill="#c9dce4" stroke="#756f61" stroke-width="1.15" stroke-linejoin="round">{water_paths}</g>
  <g fill="none" stroke="#91b9c8" stroke-width="0.8" stroke-linejoin="round" stroke-linecap="round">{river_paths}</g>
  <g fill="none" stroke="#a7a08e" stroke-width="0.65" stroke-linejoin="round">{border_paths}</g>
</svg>'''
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(svg, encoding="utf-8")


def write_line_layer_svg(parts, output, apply_gameplay_warp=True, color="#a7a08e",
                         stroke_width=0.65):
    bounds, canvas_width, canvas_height = canvas_geometry(apply_gameplay_warp)
    paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)}"/>'
        for part in parts
    )
    intrinsic_width = canvas_width * SVG_INTRINSIC_SCALE
    intrinsic_height = canvas_height * SVG_INTRINSIC_SCALE
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" width="{intrinsic_width}" height="{intrinsic_height}" viewBox="0 0 {canvas_width} {canvas_height}">
  <g fill="none" stroke="{color}" stroke-width="{stroke_width}" stroke-linejoin="round" stroke-linecap="round">{paths}</g>
</svg>'''
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(svg, encoding="utf-8")


def write_isolation_layer_svg(closed_parts, open_parts, output,
                              apply_gameplay_warp=True):
    bounds, canvas_width, canvas_height = canvas_geometry(apply_gameplay_warp)
    closed_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)} Z"/>'
        for part in closed_parts
    )
    open_paths = " ".join(
        f'<path d="{svg_path(part, bounds, canvas_width, canvas_height)}"/>'
        for part in open_parts
    )
    intrinsic_width = canvas_width * SVG_INTRINSIC_SCALE
    intrinsic_height = canvas_height * SVG_INTRINSIC_SCALE
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" width="{intrinsic_width}" height="{intrinsic_height}" viewBox="0 0 {canvas_width} {canvas_height}">
  <g fill="none" stroke="#ffffff" stroke-width="1.5" stroke-linejoin="round" stroke-linecap="round">{closed_paths} {open_paths}</g>
</svg>'''
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(svg, encoding="utf-8")


def write_domain_geojson(land_parts, water_parts, output,
                         apply_gameplay_warp=True):
    bounds, canvas_width, canvas_height = canvas_geometry(apply_gameplay_warp)

    def polygon_coordinates(parts):
        polygons = []
        for part in parts:
            ring = [[round(x, 3), round(y, 3)]
                    for x, y in raster_points(part, bounds, canvas_width, canvas_height)]
            if len(ring) < 3:
                continue
            if ring[0] != ring[-1]:
                ring.append(ring[0])
            polygons.append([ring])
        return polygons

    world_ring = [[0, 0], [canvas_width, 0], [canvas_width, canvas_height],
                  [0, canvas_height], [0, 0]]
    features = [{
        "type": "Feature",
        "properties": {"id": "ocean", "kind": "ocean", "priority": 0},
        "geometry": {"type": "Polygon", "coordinates": [world_ring]},
    }]
    for feature_id, kind, priority, parts in (
            ("land", "land", 10, land_parts),
            ("inland-water", "water", 20, water_parts)):
        coordinates = polygon_coordinates(parts)
        if coordinates:
            features.append({
                "type": "Feature",
                "properties": {"id": feature_id, "kind": kind, "priority": priority},
                "geometry": {"type": "MultiPolygon", "coordinates": coordinates},
            })
    document = {
        "type": "FeatureCollection",
        "metadata": {
            "format": "wc2-map-domains",
            "version": 1,
            "width": canvas_width,
            "height": canvas_height,
            "wrapX": True,
            "coverage": "priority",
        },
        "features": features,
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(document, ensure_ascii=True,
                                 separators=(",", ":")), encoding="utf-8")


def canvas_geometry(apply_gameplay_warp=True):
    base_bounds = projected_world_bounds(False)
    bounds = projected_world_bounds(apply_gameplay_warp)
    canvas_width = round(WIDTH * (bounds[2] - bounds[0]) / (base_bounds[2] - base_bounds[0]))
    canvas_height = round(HEIGHT * (bounds[3] - bounds[1]) / (base_bounds[3] - base_bounds[1]))
    return bounds, canvas_width, canvas_height


def raster_points(part, bounds, canvas_width, canvas_height):
    min_x, min_y, max_x, max_y = bounds
    return [
        (
            PADDING + (x - min_x) * (canvas_width - PADDING * 2) / (max_x - min_x),
            PADDING + (y - min_y) * (canvas_height - PADDING * 2) / (max_y - min_y),
        )
        for x, y in part
    ]


def write_layer_png(parts, output, kind, apply_gameplay_warp=True,
                    land_part_count=None, river_parts=()):
    bounds, canvas_width, canvas_height = canvas_geometry(apply_gameplay_warp)
    if kind == "background":
        image = Image.new("RGBA", (canvas_width, canvas_height), "#c9dce4")
        draw = ImageDraw.Draw(image)
        land_part_count = len(parts) if land_part_count is None else land_part_count
        for part in parts[:land_part_count]:
            points = raster_points(part, bounds, canvas_width, canvas_height)
            draw.polygon(points, fill="#e9e2cf")
            draw.line(points + [points[0]], fill="#756f61", width=1, joint="curve")
        for part in parts[land_part_count:]:
            points = raster_points(part, bounds, canvas_width, canvas_height)
            draw.polygon(points, fill="#c9dce4")
            draw.line(points + [points[0]], fill="#756f61", width=1, joint="curve")
        for part in river_parts:
            draw.line(raster_points(part, bounds, canvas_width, canvas_height),
                      fill="#91b9c8", width=1, joint="curve")
    else:
        image = Image.new("RGBA", (canvas_width, canvas_height), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        for part in parts:
            draw.line(
                raster_points(part, bounds, canvas_width, canvas_height),
                fill=(167, 160, 142, 210), width=1, joint="curve")
    output.parent.mkdir(parents=True, exist_ok=True)
    image.save(output)


def write_preview_png(land_parts, border_parts, water_parts, river_parts, output,
                      apply_gameplay_warp=True):
    bounds, canvas_width, canvas_height = canvas_geometry(apply_gameplay_warp)
    image = Image.new("RGBA", (canvas_width, canvas_height), "#c9dce4")
    draw = ImageDraw.Draw(image)
    for part in land_parts:
        points = raster_points(part, bounds, canvas_width, canvas_height)
        draw.polygon(points, fill="#e9e2cf")
        draw.line(points + [points[0]], fill="#756f61", width=1, joint="curve")
    for part in water_parts:
        points = raster_points(part, bounds, canvas_width, canvas_height)
        draw.polygon(points, fill="#c9dce4")
        draw.line(points + [points[0]], fill="#756f61", width=1, joint="curve")
    for part in river_parts:
        draw.line(raster_points(part, bounds, canvas_width, canvas_height),
                  fill="#91b9c8", width=1, joint="curve")
    for part in border_parts:
        draw.line(raster_points(part, bounds, canvas_width, canvas_height),
                  fill="#a7a08e", width=1, joint="curve")
    output.parent.mkdir(parents=True, exist_ok=True)
    image.save(output)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--land", type=Path, required=True)
    parser.add_argument("--borders", type=Path, required=True)
    parser.add_argument("--disputed-borders", type=Path)
    parser.add_argument("--lakes", type=Path)
    parser.add_argument("--rivers", type=Path)
    parser.add_argument("--ocean", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--preview-png", type=Path)
    parser.add_argument("--standard-output", type=Path)
    parser.add_argument("--standard-preview-png", type=Path)
    parser.add_argument("--background-png", type=Path)
    parser.add_argument("--border-layer-png", type=Path)
    parser.add_argument("--background-svg", type=Path)
    parser.add_argument("--border-layer-svg", type=Path)
    parser.add_argument("--river-layer-svg", type=Path)
    parser.add_argument("--isolation-layer-svg", type=Path)
    parser.add_argument("--domain-geojson", type=Path)
    parser.add_argument("--domain-layer-svg", type=Path)
    parser.add_argument("--simplify-tolerance", type=float, default=0.0)
    args = parser.parse_args()
    land = replace_island_geometries(read_shapes(args.land))
    borders = read_boundary_shapes(args.borders, "CN")
    if args.disputed_borders:
        borders.extend(read_boundary_shapes(args.disputed_borders, "CN"))
    lakes = read_named_shapes(args.lakes, LAKE_NAMES) if args.lakes else []
    rivers = read_named_shapes(args.rivers, RIVER_NAMES) if args.rivers else []
    if args.rivers:
        rivers.extend([list(part) for part in SUPPLEMENTAL_RIVER_PARTS])
    caspian = read_caspian_shapes(args.ocean) if args.ocean else []
    projected_land = simplify_parts(
        project_parts(land, apply_landmass_adjustments=True, apply_island_emphasis=True),
        args.simplify_tolerance)
    projected_borders = simplify_parts(project_parts(borders), args.simplify_tolerance)
    inland_water = caspian + lakes + [
        list(part) for part in SUPPLEMENTAL_INLAND_WATER_PARTS
    ]
    projected_water = simplify_parts(project_parts(inland_water), args.simplify_tolerance)
    projected_rivers = simplify_parts(project_parts(rivers), args.simplify_tolerance)
    write_svg(
        projected_land,
        projected_borders,
        args.output,
        water_parts=projected_water,
        river_parts=projected_rivers,
    )
    if args.preview_png:
        write_preview_png(projected_land, projected_borders, projected_water,
                          projected_rivers, args.preview_png)
    if args.background_png:
        write_layer_png(projected_land + projected_water, args.background_png, "background",
                        land_part_count=len(projected_land), river_parts=projected_rivers)
    if args.background_svg:
        write_svg(projected_land, [], args.background_svg,
                  water_parts=projected_water, river_parts=projected_rivers)
    if args.border_layer_png:
        write_layer_png(projected_borders, args.border_layer_png, "auxiliary")
    if args.border_layer_svg:
        write_line_layer_svg(projected_borders, args.border_layer_svg)
    if args.river_layer_svg:
        write_line_layer_svg(projected_rivers, args.river_layer_svg,
                             color="#5e9db8", stroke_width=0.8)
    if args.isolation_layer_svg:
        write_isolation_layer_svg(projected_land + projected_water, projected_rivers,
                                  args.isolation_layer_svg)
    if args.domain_geojson:
        write_domain_geojson(projected_land, projected_water, args.domain_geojson)
    if args.domain_layer_svg:
        write_isolation_layer_svg(projected_land + projected_water, [],
                                  args.domain_layer_svg)
    if args.standard_output:
        standard_water = simplify_parts(
            project_parts(inland_water, apply_gameplay_warp=False), args.simplify_tolerance)
        standard_rivers = simplify_parts(
            project_parts(rivers, apply_gameplay_warp=False), args.simplify_tolerance)
        write_svg(
            simplify_parts(project_parts(land, apply_gameplay_warp=False), args.simplify_tolerance),
            simplify_parts(project_parts(borders, apply_gameplay_warp=False), args.simplify_tolerance),
            args.standard_output,
            apply_gameplay_warp=False,
            water_parts=standard_water,
            river_parts=standard_rivers,
        )
        if args.standard_preview_png:
            write_preview_png(
                simplify_parts(project_parts(land, apply_gameplay_warp=False),
                               args.simplify_tolerance),
                simplify_parts(project_parts(borders, apply_gameplay_warp=False),
                               args.simplify_tolerance),
                standard_water,
                standard_rivers,
                args.standard_preview_png,
                apply_gameplay_warp=False,
            )


if __name__ == "__main__":
    main()

"""Extract seamless, unlabelled surfaces from the original zone atlas (Pillow)."""
from pathlib import Path
import struct
import xml.etree.ElementTree as ET
from PIL import Image, ImageStat, ImageOps, ImageEnhance
import math

assets = Path(__file__).resolve().parents[2] / "WC2" / "assets"
records = (assets / "area1.bin").read_bytes()
atlas = Image.open(assets / "m1_zone12_1.webp").convert("RGBA")
root = ET.fromstring("<root>" + (assets / "m1_zone12_1.xml").read_text() + "</root>")
for terrain, name in [(0, "land"), (1, "sea")]:
    best = None
    for entry in root.iter("Image"):
        a = entry.attrib
        area = int(a["name"].split(".")[0])
        if struct.unpack_from("<i", records, 4 + area * 44 + 40)[0] != terrain:
            continue
        x, y, w, h = [int(a[key]) for key in ("x", "y", "w", "h")]
        for dy in range(8, h - 40, 8):
            for dx in range(8, w - 40, 8):
                patch = atlas.crop((x + dx, y + dy, x + dx + 32, y + dy + 32))
                if patch.getchannel("A").getextrema() != (255, 255):
                    continue
                stats = ImageStat.Stat(patch.convert("RGB"))
                # Exclude labels, coast shadows and map symbols; retain surface grain.
                lo, hi = (185, 205) if terrain == 0 else (72, 88)
                if not lo <= stats.mean[0] <= hi:
                    continue
                score = sum(stats.var)
                if best is None or score < best[0]:
                    best = score, patch, a["name"], (x + dx, y + dy)
    _, patch, source, point = best
    tile = Image.new("RGB", (64, 64))
    tile.paste(patch, (0, 0))
    tile.paste(ImageOps.mirror(patch), (32, 0))
    tile.paste(ImageOps.flip(patch), (0, 32))
    tile.paste(ImageOps.flip(ImageOps.mirror(patch)), (32, 32))
    if terrain == 1:
        # The small-mesh map's uninterrupted dark fill reads heavier than the
        # legacy sea artwork. Lift toward paper white while retaining its grain.
        tile = Image.blend(tile, Image.new("RGB", tile.size, (255, 255, 255)), 0.33)
        # Preserve the original grain, but make it visible at gameplay zoom levels.
        # Periodic ripples tile seamlessly and keep disabled water distinct from land.
        tile = ImageEnhance.Contrast(tile).enhance(3.0)
        for y in range(64):
            for x in range(64):
                wave = 2.4 * math.sin(2 * math.pi * (y / 16 + .08 * math.sin(x * math.pi / 32)))
                rgb = tile.getpixel((x, y))
                tile.putpixel((x, y), tuple(max(0, min(255, round(c + wave))) for c in rgb))
    destination = assets / "maps" / "surfaces" / f"disabled-{name}.png"
    destination.parent.mkdir(parents=True, exist_ok=True)
    tile.save(destination)
    print(name, source, point, ImageStat.Stat(tile).mean)

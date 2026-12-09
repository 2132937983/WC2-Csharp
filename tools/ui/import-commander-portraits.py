"""Build original-compatible full-size and small commander portraits from materials.

Run from any directory: python tools/ui/import-commander-portraits.py
Requires Pillow. Originals are retained; commander ability definitions are never changed.
"""
from pathlib import Path
import re
import xml.etree.ElementTree as ET

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "WC2" / "assets"
COMMANDERS = {
    "Bradley": "bradley",
    "Eisenhower": "eisenhower",
    "Kluge": "kluge",
    "Rundstedt": "rundstedt",
    "Simonds": "simonds",
}


def build():
    atlas = Image.new("RGBA", (128 * len(COMMANDERS), 108))
    images = ET.Element("Images")
    photos = []
    for index, (name, stem) in enumerate(COMMANDERS.items()):
        with Image.open(ROOT / "materials" / (stem + ".png")) as source:
            portrait = source.convert("RGBA")
        bounds = portrait.getchannel("A").getbbox()
        if bounds is None:
            raise ValueError(f"Empty portrait: {stem}")
        portrait = portrait.crop(bounds)
        # Same logical height as original GeneralPhoto portraits; @2x stores twice that.
        width = max(2, round(portrait.width * 520 / portrait.height / 2) * 2)
        full = portrait.resize((width, 520), Image.Resampling.LANCZOS)
        filename = f"general_{stem}"
        full.save(ASSETS / (filename + "@2x.webp"), lossless=True, method=6)
        photos.append(ET.Element("general", name=name, filename=filename + ".webp",
                                 w=str(width // 2), h="260", refx=str(width // 4)))
        small = portrait.copy()
        small.thumbnail((125, 105), Image.Resampling.LANCZOS)
        x, y = index * 128 + 1, 1
        atlas.paste(small, (x, y))  # Preserve RGBA instead of applying alpha a second time.
        for prefix in ("general_", "match_general_"):
            ET.SubElement(images, "Image", name=prefix + stem + ".png", x=str(x), y=str(y),
                          w=str(small.width), h=str(small.height), refx="0", refy=str(small.height - 5))
        print(f"{name}: full {width}x520, small {small.width}x{small.height}")
    atlas.save(ASSETS / "general_extra_hd.webp", lossless=True, method=6)
    ET.indent(images, space="    ")
    (ASSETS / "general_extra_hd.xml").write_text(
        '<Texture name="general_extra_hd.webp" />\n' + ET.tostring(images, encoding="unicode") + "\n",
        encoding="utf-8")
    path = ASSETS / "generalphotos.xml"
    text = path.read_text(encoding="utf-8")
    for photo in photos:
        pattern = r'^[ \t]*<general\b[^>]*\bname="' + re.escape(photo.get("name")) + r'"[^>]*/>\s*\n'
        text = re.sub(pattern, "", text, flags=re.MULTILINE)
    entries = "".join("\t" + ET.tostring(photo, encoding="unicode") + "\n" for photo in photos)
    text = text.replace("</generals>", entries + "</generals>")
    path.write_text(text, encoding="utf-8")


if __name__ == "__main__":
    build()

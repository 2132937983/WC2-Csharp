"""Extract the original flag while removing its tinted circular base.

The strategy-ribbon flag is neutral ivory; its base and cloth are green-tinted.
Use that separation rather than cutting off a rectangle through the flagpole.
Requires Pillow. Run from the repository root.
"""
from pathlib import Path
import argparse
import xml.etree.ElementTree as ET
from PIL import Image, ImageFilter


def extract_flag(atlas_xml: Path) -> tuple[Image.Image, Image.Image]:
    root = ET.fromstring("<atlas>" + atlas_xml.read_text(encoding="utf-8") + "</atlas>")
    entry = root.find("Images/Image[@name='label_strategy.png']")
    if entry is None:
        raise ValueError("Missing original strategy ribbon")
    x, y, width, height = (int(entry.get(key)) for key in ("x", "y", "w", "h"))
    with Image.open(atlas_xml.parent / root.find("Texture").get("name")) as atlas:
        # Include the entire emblem, not just the lower circular base.
        source = atlas.convert("RGBA").crop((x + 16, y + 380, x + width - 12, y + height - 15))
    mask = Image.new("L", source.size)
    values = []
    for red, green, blue, alpha in source.get_flattened_data():
        brightness = min(red, green, blue)
        green_cast = green - (red + blue) / 2
        # Soft thresholds preserve antialiasing at the white flag/pole edges.
        ivory = max(0, min(1, (brightness - 175) / 55))
        neutral = max(0, min(1, (25 - green_cast) / 18))
        values.append(round(alpha * ivory * neutral))
    mask.putdata(values)
    bounds = mask.point(lambda value: 255 if value > 32 else 0).getbbox()
    if bounds is None:
        raise ValueError("No ivory flag pixels found")
    mask = mask.crop(bounds)
    if mask.height < 25 or mask.width < 15:
        raise ValueError("Extraction lost the flag or pole")
    padding = 4
    result = Image.new("RGBA", (mask.width + padding * 2, mask.height + padding * 2))
    # A restrained dark outline keeps the silhouette legible on woven cloth.
    outline_mask = mask.filter(ImageFilter.MaxFilter(3)).point(lambda value: round(value * .8))
    outline = Image.new("RGBA", mask.size, (69, 44, 27, 0))
    outline.putalpha(outline_mask)
    result.alpha_composite(outline, (padding + 1, padding + 1))
    ink = Image.new("RGBA", mask.size, (252, 247, 226, 0))
    ink.putalpha(mask)
    result.alpha_composite(ink, (padding, padding))
    return result, source


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--atlas-xml", type=Path, default=Path("WC2/assets/cardtex_hd.xml"))
    parser.add_argument("--output", type=Path, default=Path("WC2/assets/ui/scenario-editor/country-icon.png"))
    parser.add_argument("--preview", type=Path)
    args = parser.parse_args()
    icon, source = extract_flag(args.atlas_xml)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    icon.save(args.output)
    if args.preview:
        preview = Image.new("RGBA", (256, 128), (85, 69, 48, 255))
        source.thumbnail((110, 110), Image.Resampling.LANCZOS)
        preview.alpha_composite(source, (8, (128 - source.height) // 2))
        enlarged = icon.resize((icon.width * 2, icon.height * 2), Image.Resampling.NEAREST)
        enlarged.thumbnail((110, 110), Image.Resampling.LANCZOS)
        preview.alpha_composite(enlarged, (140, (128 - enlarged.height) // 2))
        args.preview.parent.mkdir(parents=True, exist_ok=True)
        preview.save(args.preview)
    print(f"Wrote {args.output}: {icon.width}x{icon.height}, original flag and pole, no tinted base")


if __name__ == "__main__":
    main()

"""Build the editor's folded-map pictogram in the original ivory/brown palette.

Simple production UI artwork, rasterized locally with Pillow; no API call.
"""
from pathlib import Path
from PIL import Image, ImageDraw


def build_icon(size: int = 64) -> Image.Image:
    scale = 4
    image = Image.new("RGBA", (size * scale, size * scale))
    draw = ImageDraw.Draw(image)
    unit = size * scale / 100
    def points(values):
        return [(round(x * unit), round(y * unit)) for x, y in values]
    outline = [(12, 25), (37, 15), (61, 24), (85, 14), (85, 76), (61, 86), (37, 77), (12, 87)]
    shadow = [(x + 2, y + 3) for x, y in outline]
    draw.polygon(points(shadow), fill=(69, 44, 27, 190))
    draw.polygon(points(outline), fill=(252, 247, 226, 255))
    draw.polygon(points([(37, 15), (61, 24), (61, 86), (37, 77)]), fill=(236, 226, 197, 255))
    ink = (80, 56, 33, 255)
    draw.line(points(outline + [outline[0]]), fill=ink, width=round(2.3 * unit), joint="curve")
    for seam in [[(37, 17), (37, 76)], [(61, 26), (61, 84)]]:
        draw.line(points(seam), fill=ink, width=round(1.8 * unit))
    return image.resize((size, size), Image.Resampling.LANCZOS)


if __name__ == "__main__":
    output = Path("WC2/assets/ui/scenario-editor/map-icon.png")
    output.parent.mkdir(parents=True, exist_ok=True)
    build_icon().save(output)
    print(f"Wrote {output}: folded-map silhouette, original ivory/brown palette")

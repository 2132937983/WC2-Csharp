"""Notebook and pencil for the editor, matching the existing ivory UI glyphs."""
from pathlib import Path
from PIL import Image, ImageDraw


def build():
    size, supersample = 64, 4
    image = Image.new("RGBA", (size * supersample, size * supersample))
    draw = ImageDraw.Draw(image)
    def points(values):
        return [(round(x * supersample), round(y * supersample)) for x, y in values]
    ink = (38, 48, 45, 255)
    book = [(10, 10), (42, 7), (47, 53), (15, 57)]
    draw.polygon(points([(x+2, y+2) for x, y in book]), fill=(20, 28, 25, 155))
    draw.polygon(points(book), fill=(246, 237, 204, 255))
    draw.line(points(book+[book[0]]), fill=ink, width=2*supersample, joint="curve")
    draw.polygon(points([(10, 10), (17, 9), (22, 56), (15, 57)]), fill=(83, 97, 88, 255))
    for y in (21, 29, 37):
        draw.line(points([(24, y), (37, y-1)]), fill=(128, 114, 83, 255), width=supersample)
    pencil = [(28, 47), (49, 13), (57, 18), (36, 52), (26, 57)]
    draw.polygon(points(pencil), fill=(252, 244, 218, 255))
    draw.line(points(pencil+[pencil[0]]), fill=ink, width=2*supersample, joint="curve")
    draw.line(points([(33, 47), (53, 16)]), fill=(180, 151, 95, 255), width=2*supersample)
    draw.polygon(points([(26, 57), (29, 49), (34, 53)]), fill=ink)
    return image.resize((size, size), Image.Resampling.LANCZOS)


if __name__ == "__main__":
    folder = Path("WC2/assets/ui/scenario-editor")
    artwork = build()
    normal = Image.new("RGBA", artwork.size)
    normal.alpha_composite(artwork.resize((52, 52), Image.Resampling.LANCZOS), (6, 6))
    normal.save(folder / "editor-toggle.png")
    pressed = Image.new("RGBA", normal.size)
    small = artwork.resize((44, 44), Image.Resampling.LANCZOS)
    pressed.alpha_composite(small, (10, 11))
    pressed.save(folder / "editor-toggle-pressed.png")

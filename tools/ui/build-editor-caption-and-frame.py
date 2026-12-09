"""Build an original-menu-sized caption and a restrained parchment dialog.

The caption uses local Microsoft YaHei Bold; only raster glyphs ship in the game.
Glyph centers and canvas dimensions come from m_buttontext_commander.png.
The dialog reuses the editor parchment grain, with a complete new bronze frame.
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageFilter, ImageEnhance

OUT = Path("WC2/assets/ui/scenario-editor")


def caption():
    scale = 4
    canvas = Image.new("RGBA", (162*scale, 41*scale))
    font = ImageFont.truetype("C:/Windows/Fonts/msyhbd.ttc", 50*scale)
    for character, center in zip("\u7f16\u8f91\u5668", (20, 81.5, 143)):
        mask = Image.new("L", (100*scale, 100*scale))
        ImageDraw.Draw(mask).text((10*scale, 0), character, font=font, fill=255)
        mask = mask.crop(mask.getbbox())
        ratio = min(36*scale/mask.width, 37*scale/mask.height)
        mask = mask.resize((round(mask.width*ratio), round(mask.height*ratio)), Image.Resampling.LANCZOS)
        glyph = Image.new("L", canvas.size)
        glyph.paste(mask, (round(center*scale-mask.width/2), round((41*scale-mask.height)/2)))
        outline = glyph.filter(ImageFilter.MaxFilter(4*scale+1))
        canvas = Image.alpha_composite(canvas, Image.merge("RGBA", (
            Image.new("L", canvas.size, 255), Image.new("L", canvas.size, 229),
            Image.new("L", canvas.size, 143), outline)))
        canvas = Image.alpha_composite(canvas, Image.merge("RGBA", (
            Image.new("L", canvas.size, 110), Image.new("L", canvas.size, 76),
            Image.new("L", canvas.size, 18), glyph)))
    canvas.resize((162, 41), Image.Resampling.LANCZOS).save(OUT / "menu-editor@2x.png")


def dialog():
    size = (1024, 512)
    result = Image.new("RGBA", size)
    draw = ImageDraw.Draw(result)
    draw.rounded_rectangle((7, 10, 1019, 508), radius=24, fill=(10, 8, 6, 120))
    draw.rounded_rectangle((3, 3, 1013, 499), radius=22, fill=(45, 34, 22, 255))
    draw.rounded_rectangle((7, 7, 1009, 495), radius=19, fill=(151, 122, 78, 255))
    draw.rounded_rectangle((11, 11, 1005, 491), radius=16, fill=(68, 51, 32, 255))
    paper = Image.open(OUT / "paper.png").convert("RGB")
    paper = paper.crop((360, 60, 820, 300)).resize(size, Image.Resampling.LANCZOS)
    paper = ImageEnhance.Color(paper).enhance(.65)
    paper = Image.blend(paper, Image.new("RGB", size, (230, 214, 175)), .30).convert("RGBA")
    mask = Image.new("L", size)
    ImageDraw.Draw(mask).rounded_rectangle((15, 15, 1001, 487), radius=13, fill=255)
    result.alpha_composite(Image.composite(paper, Image.new("RGBA", size), mask))
    draw = ImageDraw.Draw(result)
    draw.line((45, 120, 971, 120), fill=(177, 155, 116, 255), width=2)
    draw.line((45, 122, 971, 122), fill=(249, 237, 210, 255), width=2)
    result.save(OUT / "confirm-board.png")


def hint_plate():
    size = (1024, 96)
    grain = Image.open(OUT / "leather.png").convert("RGB").crop((15, 5, 940, 34)).resize(size, Image.Resampling.LANCZOS)
    grain = Image.blend(grain, Image.new("RGB", size, (55, 37, 23)), .35).convert("RGBA")
    result = Image.new("RGBA", size)
    draw = ImageDraw.Draw(result)
    draw.rounded_rectangle((0, 0, 1023, 95), radius=8, fill=(27, 21, 15, 255))
    draw.rounded_rectangle((2, 2, 1021, 93), radius=7, fill=(135, 106, 65, 255))
    mask = Image.new("L", size)
    ImageDraw.Draw(mask).rounded_rectangle((4, 4, 1019, 91), radius=5, fill=255)
    result.alpha_composite(Image.composite(grain, Image.new("RGBA", size), mask))
    result.save(OUT / "hint-plate.png")


if __name__ == "__main__":
    caption()
    dialog()
    hint_plate()

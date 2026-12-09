"""Reuse WC2 cloth ribbons without their old category emblems (requires Pillow)."""
from pathlib import Path
import xml.etree.ElementTree as ET
from PIL import Image


if __name__ == "__main__":
    root = ET.fromstring("<atlas>" + Path("WC2/assets/cardtex_hd.xml").read_text(encoding="utf-8") + "</atlas>")
    atlas = Image.open("WC2/assets/cardtex_hd.webp").convert("RGBA")
    for kind, name in [("map", "label_development.png"), ("country", "label_strategy.png"), ("unit", "label_groundforces.png")]:
        entry = root.find(f"Images/Image[@name='{name}']")
        x, y, width, height = (int(entry.get(key)) for key in ("x", "y", "w", "h"))
        ribbon = atlas.crop((x, y, x + width, y + height))
        alpha = ribbon.getchannel("A")
        # Replace the complete emblem area. Reusing the same cloth columns
        # preserves its vertical stripe; retaining alpha keeps the V-shaped end.
        for top in range(380, height, 60):
            count = min(60, height - top)
            ribbon.paste(ribbon.crop((12, 250, width - 10, 250 + count)), (12, top))
        ribbon.putalpha(alpha)
        target = Path(f"WC2/assets/ui/scenario-editor/ribbon-{kind}.png")
        ribbon.resize((128, 224), Image.Resampling.LANCZOS).save(target)
        print(f"Wrote {target}: original cloth and alpha outline, category emblem removed")

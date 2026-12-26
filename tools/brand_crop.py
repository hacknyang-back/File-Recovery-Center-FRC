#!/usr/bin/env python3
"""Make the Rescue pictures of Bokgunyang from docs/brand/rescue-card.webp, the picture in Rescue's card on the HackNyang home page.

usage: python tools/brand_crop.py        needs Pillow (only to remake the pictures, not to build or run Bokgunyang)
  src/Frc.App/rescue.png        the whole card: the picture in a lime ring, transparent outside
  src/Frc.App/rescue-face.png   the same picture closer to the face, for 48 px and down
  src/Frc.App/app.ico           16 to 48 px the face, 64 px and up the card
  docs/readme/rescue.png, rescue-face.png   for the README
The ring has the measures of the home page (css/site.css, .ring). Where the picture comes from: docs/brand/PROVENANCE.md.
"""
import io
import struct
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
RING, INK = "#c6f000", "#3b2519"        # --c of .c-rescue and --ink of the home page
FACE = (53, 6, 257, 210)                # the whole head with ears and goggles, centred, inside a circle; inside the 300 px source
BIG = 1408                              # work size: every picture below is a downscale of it
SMALL = 48                              # up to this size the face, above it the card


def disc(margin):
    m = Image.new("L", (BIG, BIG), 0)
    ImageDraw.Draw(m).ellipse((margin, margin, BIG - 1 - margin, BIG - 1 - margin), fill=255)
    return m


def card(picture, ink=2.5 / 124, ring=.045):
    """The picture in a ring; ink and ring are widths as a share of the whole."""
    ink, edge = BIG * ink, BIG * (ink + ring)
    side = round(BIG - 2 * edge)
    c = Image.new("RGBA", (BIG, BIG), RING)
    c.paste(picture.resize((side, side), Image.LANCZOS), (round(edge), round(edge)), disc(edge).crop((round(edge), round(edge), round(edge) + side, round(edge) + side)))
    out = Image.new("RGBA", (BIG, BIG), INK)
    out.paste(c, (0, 0), disc(ink))
    out.putalpha(disc(0))
    return out


def ico(path, frames):
    """An .ico with one PNG per size, in the order given."""
    head = struct.pack("<HHH", 0, 1, len(frames))
    at = len(head) + 16 * len(frames)
    table, data = b"", b""
    for size, image in frames:
        b = io.BytesIO()
        image.save(b, "PNG", optimize=True)
        blob = b.getvalue()
        table += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(blob), at + len(data))
        data += blob
    path.write_bytes(head + table + data)


def main() -> None:
    picture = Image.open(ROOT / "docs/brand/rescue-card.webp").convert("RGB")
    assert picture.size == (300, 300) and min(FACE) >= 0 and max(FACE) <= 300, "the face box must stay inside the source"
    whole, face = card(picture), card(picture.crop(FACE), ink=0, ring=.06)

    def at(size, source=None):
        return (source or (face if size <= SMALL else whole)).resize((size, size), Image.LANCZOS)

    app, readme = ROOT / "src/Frc.App", ROOT / "docs/readme"
    for path, image in ((app / "rescue.png", at(512)), (app / "rescue-face.png", at(192, face)),
                        (readme / "rescue.png", at(240)), (readme / "rescue-face.png", at(80, face))):
        image.save(path, optimize=True)
        print(path.relative_to(ROOT).as_posix(), image.size[0])
    ico(app / "app.ico", [(n, at(n)) for n in (16, 20, 24, 32, 40, 48, 64, 128, 256)])
    print("src/Frc.App/app.ico")


if __name__ == "__main__":
    main()

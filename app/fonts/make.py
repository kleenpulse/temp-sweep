# Cuts the fonts the window uses out of the variable fonts of Google Fonts, because WPF reads neither
# variable fonts nor letter spacing. Only needed to change them. Bun has no font tools, so this is Python:
#   uv run --no-project --with fonttools python -I app/fonts/make.py <folder with the two .ttf files>
# Figtree: github.com/google/fonts/tree/main/ofl/figtree
# Mozilla Text: github.com/google/fonts/tree/main/ofl/mozillatext
import sys
from pathlib import Path

from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont

source, here = Path(sys.argv[1]), Path(__file__).parent
LATIN = [*range(0x20, 0x7F), *range(0xA0, 0x180), 0x2010, 0x2011, 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D,
         0x2022, 0x2026, 0x2192, 0x2212]
CAPS = [*range(0x20, 0x61), 0xB7, 0x2022, 0x2026, 0x2192]


def cut(file, weight, style, out, chars, family=None, tracking=0.0):
    font = instantiateVariableFont(TTFont(next(source.glob(file))), {"wght": weight})
    options = Options()
    options.layout_features = ["kern", "mark", "ccmp", "locl", "tnum", "lnum"]
    options.hinting = False
    subsetter = Subsetter(options)
    subsetter.populate(unicodes=chars)
    subsetter.subset(font)

    names = font["name"]
    family = family or names.getBestFamilyName()
    plain = style == "Regular"
    values = {1: family if plain else f"{family} {style}", 2: "Regular", 3: f"TempSweep {family} {style}",
              4: f"{family} {style}", 6: f"{family}-{style}".replace(" ", ""), 16: family, 17: style}
    names.names = [n for n in names.names if n.nameID in (0, 13, 14)]
    for name_id, text in values.items():
        names.setName(text, name_id, 3, 1, 0x409)
    font["OS/2"].usWeightClass = weight
    font["OS/2"].fsSelection = font["OS/2"].fsSelection & ~0x21 | 0x40
    font["head"].macStyle = 0

    if tracking:
        extra = round(font["head"].unitsPerEm * tracking)
        font["hmtx"].metrics = {g: (w + extra if w else 0, lsb) for g, (w, lsb) in font["hmtx"].metrics.items()}
    font.save(here / out)


cut("*igtree*.ttf", 600, "SemiBold", "figtree-semibold.ttf", LATIN)
cut("*igtree*.ttf", 600, "SemiBold", "figtree-readout.ttf", CAPS, family="Figtree Readout", tracking=0.1)
cut("*ozilla*ext*.ttf", 400, "Regular", "mozillatext-regular.ttf", LATIN)
cut("*ozilla*ext*.ttf", 600, "SemiBold", "mozillatext-semibold.ttf", LATIN)

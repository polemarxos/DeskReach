"""Draws DeskReach/app.ico and docs/icon-256.png (needs rsvg-convert and Pillow)."""
import io, os, subprocess
from PIL import Image
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FRAME = "#1e293b"
CURSOR = "M0 0L0 200L46 158L78 232L116 215L84 143L146 143Z"

def svg(size):
    small = size <= 24
    # frame and screen; small sizes get a thicker cursor edge
    shapes = ('<rect x="28" y="64" width="400" height="290" rx="34"/>'
              '<path d="M194 350h68l10 56h-88z"/><rect x="146" y="398" width="164" height="28" rx="14"/>')
    edge = 26 if small else 20
    cur = f'<g transform="translate(262,196) scale(1.22)"><path d="{CURSOR}" stroke-linejoin="round" paint-order="stroke" '
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="8 30 466 466"><defs><linearGradient id="s" x1="0" y1="0" x2="1" y2="1">
<stop offset="0" stop-color="#38bdf8"/><stop offset="1" stop-color="#1d4ed8"/></linearGradient></defs>
<g fill="#e2e8f0" stroke="#e2e8f0" stroke-width="20" stroke-linejoin="round">{shapes}</g>{cur}fill="#e2e8f0" stroke="#e2e8f0" stroke-width="{edge + 17}"/></g>
<g fill="{FRAME}">{shapes}</g><rect x="50" y="86" width="356" height="246" rx="20" fill="url(#s)"/>
{cur}fill="#fff" stroke="{FRAME}" stroke-width="{edge}"/></g></svg>'''

def render(size):
    png = subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size)], input=svg(size).encode(), capture_output=True, check=True).stdout
    return Image.open(io.BytesIO(png)).convert("RGBA")

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
imgs = [render(s) for s in sizes]
imgs[-1].save(os.path.join(ROOT, "DeskReach", "app.ico"), format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
imgs[-1].save(os.path.join(ROOT, "docs", "icon-256.png"))

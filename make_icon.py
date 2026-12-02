"""Draws the app icon: a mouse with a green battery next to it.
Run (any Python with Pillow):  python make_icon.py  ->  HatorBatteryTray.ico
"""

from pathlib import Path

from PIL import Image, ImageDraw

S = 1024  # draw large, then scale down (smooth edges)


def draw() -> Image.Image:
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # mouse: rounded dark grey body with a lighter outline
    mx0, my0, mx1, my1 = 110, 90, 590, 930
    d.rounded_rectangle((mx0, my0, mx1, my1), radius=240, fill=(52, 56, 64), outline=(120, 128, 140), width=22)
    # split between the buttons, and the wheel
    cx = (mx0 + mx1) // 2
    d.line((cx, my0 + 20, cx, 430), fill=(120, 128, 140), width=18)
    d.line((mx0 + 20, 430, mx1 - 20, 430), fill=(120, 128, 140), width=18)
    d.rounded_rectangle((cx - 32, 190, cx + 32, 330), radius=32, fill=(76, 194, 255))  # wheel

    # green battery, bottom right
    bx0, by0, bx1, by1 = 560, 430, 960, 930
    d.rounded_rectangle((bx0, by0 + 50, bx1, by1), radius=60, fill=(30, 32, 36), outline=(230, 230, 230), width=26)
    d.rounded_rectangle(((bx0 + bx1) // 2 - 70, by0, (bx0 + bx1) // 2 + 70, by0 + 70), radius=20, fill=(230, 230, 230))
    # charge level (3 green bars)
    inner_top, inner_bot = by0 + 100, by1 - 50
    h = (inner_bot - inner_top - 2 * 24) // 3
    for i in range(3):
        y1 = inner_bot - i * (h + 24)
        d.rounded_rectangle((bx0 + 50, y1 - h, bx1 - 50, y1), radius=24, fill=(60, 220, 120))
    return img


if __name__ == "__main__":
    out = Path(__file__).with_name("HatorBatteryTray.ico")
    draw().save(out, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    draw().resize((256, 256), Image.LANCZOS).save(out.with_suffix(".png"))
    print("saved:", out)

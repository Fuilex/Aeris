#!/usr/bin/env python3
"""
Builds clean Apple-editorial showcase banners for the GitHub README
from high-DPI SnapshotTool renders in .build/screenshots/.

Outputs:
  docs/images/hero-showcase.png     (3-panel: Light Pro 2 | Dark Pro 2 | Dark Max)
  docs/images/welcome-showcase.png  (2-panel: Welcome Tour Step 1 & Interactive Modes Step 2)
  docs/images/settings-popup.png    (2-panel: Settings View & Connection Pop-up)
"""

from __future__ import annotations

import math
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageStat

WORKSPACE = Path(__file__).resolve().parent.parent
SRC_DIR = WORKSPACE / ".build" / "screenshots"
OUT_DIR = WORKSPACE / "docs" / "images"


def make_studio_backdrop(w: int, h: int, tone: str = "obsidian") -> Image.Image:
    """Minimalist dark-slate studio canvas with subtle soft directional glow."""
    bg = Image.new("RGBA", (w, h), (13, 15, 22, 255))
    px = bg.load()

    for y in range(h):
        fy = y / (h - 1)
        for x in range(w):
            fx = x / (w - 1)
            # Deep obsidian-charcoal vertical base gradient
            r = 12.0 + 7.0 * (1.0 - fy)
            g = 14.0 + 9.0 * (1.0 - fy)
            b = 20.0 + 13.0 * (1.0 - fy)

            # Soft radial studio spotlight top-center
            dx1 = (fx - 0.50) * 1.45
            dy1 = (fy - 0.18) * 1.55
            d1 = math.sqrt(dx1 * dx1 + dy1 * dy1)
            if d1 < 1.0:
                t = (1.0 - d1) ** 2
                if tone == "obsidian":
                    r += t * 18.0
                    g += t * 38.0
                    b += t * 72.0
                else:
                    r += t * 16.0
                    g += t * 34.0
                    b += t * 62.0

            # Delicate cool accent glow bottom-right
            dx2 = (fx - 0.84) * 1.8
            dy2 = (fy - 0.88) * 1.8
            d2 = math.sqrt(dx2 * dx2 + dy2 * dy2)
            if d2 < 1.0:
                t = (1.0 - d2) ** 2
                r += t * 8.0
                g += t * 24.0
                b += t * 36.0

            px[x, y] = (int(min(255, r)), int(min(255, g)), int(min(255, b)), 255)

    # Outer subtle rounded container mask (24px radius) so it blends cleanly on both GitHub Light & Dark themes
    mask = Image.new("L", (w, h), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle([0, 0, w - 1, h - 1], radius=24, fill=255)
    bg.putalpha(mask)

    # Crisp 1px inner border rim
    rim = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle([0.5, 0.5, w - 1.5, h - 1.5], radius=24, outline=(255, 255, 255, 26), width=1)
    return Image.alpha_composite(bg, rim)


def frame_window(src: Image.Image, target_h: int, radius: int = 16) -> Image.Image:
    """Resizes a crisp window capture, applies rounded corners + subtle glass rim."""
    ratio = target_h / src.height
    target_w = int(round(src.width * ratio))
    resized = src.convert("RGBA").resize((target_w, target_h), Image.Resampling.LANCZOS)

    mask = Image.new("L", (target_w, target_h), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle([0, 0, target_w - 1, target_h - 1], radius=radius, fill=255)
    resized.putalpha(mask)

    rim = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle([0.5, 0.5, target_w - 1.5, target_h - 1.5], radius=radius, outline=(255, 255, 255, 52), width=1)
    return Image.alpha_composite(resized, rim)


def paste_with_shadow(canvas: Image.Image, card: Image.Image, x: int, y: int, blur: int = 28, dy: int = 18, opacity: float = 0.52) -> None:
    """Composites a rounded window card onto canvas with a realistic multi-pass studio shadow."""
    pad = blur * 2
    sw = card.width + pad * 2
    sh = card.height + pad * 2

    shadow_mask = Image.new("L", (sw, sh), 0)
    shadow_mask.paste(card.getchannel("A"), (pad, pad))
    shadow_mask = shadow_mask.filter(ImageFilter.GaussianBlur(radius=blur))
    shadow_mask = shadow_mask.point(lambda a: int(a * opacity))

    shadow = Image.new("RGBA", (sw, sh), (0, 0, 0, 0))
    shadow.putalpha(shadow_mask)

    canvas.alpha_composite(shadow, dest=(x - pad, y - pad + dy))
    canvas.alpha_composite(card, dest=(x, y))


def verify_stats(path: Path) -> None:
    im = Image.open(path).convert("RGB")
    st = ImageStat.Stat(im)
    std_avg = sum(st.stddev) / 3.0
    print(f"Verified {path.name}: {im.size[0]}x{im.size[1]}, {path.stat().st_size // 1024} KB, rgb_stddev={std_avg:.1f}")
    if std_avg < 12.0:
        raise RuntimeError(f"Generated image {path.name} looks unexpectedly flat (stddev={std_avg:.1f})")


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)

    main_dark = Image.open(SRC_DIR / "main_dark.png")
    main_light = Image.open(SRC_DIR / "main_light.png")
    main_max = Image.open(SRC_DIR / "main_max_dark.png")
    welcome_0 = Image.open(SRC_DIR / "welcome_0_dark.png")
    welcome_1 = Image.open(SRC_DIR / "welcome_1_dark.png")
    settings_dark = Image.open(SRC_DIR / "settings_dark.png")
    popup_dark = Image.open(SRC_DIR / "popup_dark.png")
    eq_dark_path = SRC_DIR / "equalizer_dark.png"
    eq_dark = Image.open(eq_dark_path) if eq_dark_path.exists() else None

    # 1. Hero Showcase: 3-up (Light AirPods Pro 2 | Center Dark AirPods Pro 2 | Dark AirPods Max)
    W, H = 1600, 820
    hero = make_studio_backdrop(W, H, "obsidian")

    side_h = 620
    center_h = 696
    c_left = frame_window(main_light, side_h, radius=14)
    c_right = frame_window(main_max, side_h, radius=14)
    c_mid = frame_window(main_dark, center_h, radius=16)

    mid_x = (W - c_mid.width) // 2
    mid_y = (H - c_mid.height) // 2
    gap = 44
    left_x = mid_x - gap - c_left.width
    right_x = mid_x + c_mid.width + gap
    side_y = (H - side_h) // 2 + 8

    paste_with_shadow(hero, c_left, left_x, side_y, blur=26, dy=16, opacity=0.45)
    paste_with_shadow(hero, c_right, right_x, side_y, blur=26, dy=16, opacity=0.45)
    paste_with_shadow(hero, c_mid, mid_x, mid_y, blur=36, dy=22, opacity=0.62)

    hero_out = OUT_DIR / "hero-showcase.png"
    hero.save(hero_out, format="PNG", optimize=True)
    verify_stats(hero_out)

    # 2. Welcome Showcase: 2-up (Slide 0 Welcome Hero | Slide 1 Hardware Control Preview)
    W2, H2 = 1600, 780
    wel = make_studio_backdrop(W2, H2, "slate")

    w_h = 640
    w0 = frame_window(welcome_0, w_h, radius=15)
    w1 = frame_window(welcome_1, w_h, radius=15)
    gap2 = 64
    total_w2 = w0.width + gap2 + w1.width
    x0 = (W2 - total_w2) // 2
    y0 = (H2 - w_h) // 2

    paste_with_shadow(wel, w0, x0, y0, blur=30, dy=18, opacity=0.52)
    paste_with_shadow(wel, w1, x0 + w0.width + gap2, y0, blur=30, dy=18, opacity=0.52)

    wel_out = OUT_DIR / "welcome-showcase.png"
    wel.save(wel_out, format="PNG", optimize=True)
    verify_stats(wel_out)

    # 3. Equalizer & Settings/Pop-up Showcase (Equalizer left, Settings + Pop-up right if available)
    W3, H3 = 1600, 780
    sp = make_studio_backdrop(W3, H3, "obsidian")

    if eq_dark is not None:
        e_card = frame_window(eq_dark, 668, radius=15)
        s_card = frame_window(settings_dark, 668, radius=15)
        p_card = frame_window(popup_dark, 210, radius=14)
        gap3 = 48
        total_w3 = e_card.width + gap3 + s_card.width + gap3 + p_card.width
        if total_w3 > W3 - 80:
            # 2-up ultra-clean: Hardware Equalizer + Settings
            gap3 = 72
            total_w3 = e_card.width + gap3 + s_card.width
            ex = (W3 - total_w3) // 2
            ey = (H3 - e_card.height) // 2
            paste_with_shadow(sp, e_card, ex, ey, blur=30, dy=18, opacity=0.55)
            paste_with_shadow(sp, s_card, ex + e_card.width + gap3, ey, blur=30, dy=18, opacity=0.52)
        else:
            ex = (W3 - total_w3) // 2
            ey = (H3 - e_card.height) // 2
            paste_with_shadow(sp, e_card, ex, ey, blur=30, dy=18, opacity=0.55)
            paste_with_shadow(sp, s_card, ex + e_card.width + gap3, ey, blur=30, dy=18, opacity=0.52)
            paste_with_shadow(sp, p_card, ex + e_card.width + gap3 + s_card.width + gap3, (H3 - p_card.height) // 2, blur=26, dy=16, opacity=0.52)
    else:
        s_card = frame_window(settings_dark, 660, radius=15)
        p_card = frame_window(popup_dark, 250, radius=15)
        gap3 = 88
        total_w3 = s_card.width + gap3 + p_card.width
        sx = (W3 - total_w3) // 2
        sy = (H3 - s_card.height) // 2
        px = sx + s_card.width + gap3
        py = (H3 - p_card.height) // 2
        paste_with_shadow(sp, s_card, sx, sy, blur=30, dy=18, opacity=0.52)
        paste_with_shadow(sp, p_card, px, py, blur=30, dy=18, opacity=0.55)

    sp_out = OUT_DIR / "settings-popup.png"
    sp.save(sp_out, format="PNG", optimize=True)
    verify_stats(sp_out)


if __name__ == "__main__":
    main()

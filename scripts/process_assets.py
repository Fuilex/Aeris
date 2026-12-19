#!/usr/bin/env python3
"""
Aeris Asset Pipeline:
1. Extracts clean transparent-alpha 1024x1024 RGBA PNG hero renders from studio JPGs
   using border-seeded flood-fill + soft edge feathering + background color decontamination.
2. Creates selective HSV color-shifted anodized aluminum AirPods Max variants
   (Green, Pink, Purple, Orange) preserving metallic/chrome neutral highlights.
3. Generates 256x256 component thumbnails (left.png, right.png, case.png).
4. Generates subtle monochrome 256x256 glass-noise.png texture (~2% alpha).
5. Generates crisp multi-resolution .ico tray icons and Aeris.ico app icon.
6. Generates Apple-faithful SVG icons matching iOS 26 Control Center iconography.
"""

from __future__ import annotations
import colorsys
import math
import os
import random
from collections import deque
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageOps

WORKSPACE = Path(__file__).resolve().parent.parent
ASSETS_DIR = WORKSPACE / "src" / "Aeris.App" / "Assets"
ARTIFACTS = Path(os.environ.get("AERIS_RAW_ASSETS_DIR", str(WORKSPACE / ".build" / "raw_assets")))
ART_GEN12 = ARTIFACTS

SOURCES = {
    "pro2": ARTIFACTS / "airpods_pro_2_open_case_1797701087834.jpg",
    "pro3": ARTIFACTS / "airpods_pro_3_hero_1797701078175.jpg",
    "gen4": ARTIFACTS / "airpods_4_hero_v2_1797701114232.jpg",
    "gen3": ARTIFACTS / "airpods_3rd_gen_open_case_1797701152040.jpg",
    "gen12": ARTIFACTS / "airpods_gen1_2_studio_1797701150813.jpg",
    "max_midnight": ARTIFACTS / "airpods_max_midnight_hero_v3_1797701152000.jpg",
    "max_silver": ARTIFACTS / "airpods_max_silver_studio_1797701166479.jpg",
    "max_sky_blue": ARTIFACTS / "airpods_max_sky_blue_v2_1797701192778.jpg",
    "left_bud": ARTIFACTS / "airpods_pro_2_left_earbud_1797701152131.jpg",
}


def sample_corner_bg(img: Image.Image) -> tuple[float, float, float]:
    rgb = img.convert("RGB")
    w, h = rgb.size
    samples = []
    for cx, cy in [(8, 8), (w - 9, 8), (8, h - 9), (w - 9, h - 9), (w // 2, 8), (w // 2, h - 9)]:
        for dx in range(-4, 5, 2):
            for dy in range(-4, 5, 2):
                x = min(max(cx + dx, 0), w - 1)
                y = min(max(cy + dy, 0), h - 1)
                samples.append(rgb.getpixel((x, y)))
    n = len(samples)
    return (
        sum(p[0] for p in samples) / n,
        sum(p[1] for p in samples) / n,
        sum(p[2] for p in samples) / n,
    )


def color_dist(a: tuple[int, int, int], b: tuple[float, float, float]) -> float:
    return math.sqrt((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2 + (a[2] - b[2]) ** 2)


def extract_transparent_rgba(
    src_path: Path,
    tol_bg: float = 28.0,
    feather: float = 20.0,
    target_size: int = 1024,
    fill_ratio: float = 0.80,
    is_light_bg: bool = False,
) -> Image.Image:
    """Border-seeded flood-fill + anti-aliased edge decontamination."""
    img = Image.open(src_path).convert("RGB")
    w, h = img.size
    px = img.load()

    bg = sample_corner_bg(img)
    bg_lum = 0.299 * bg[0] + 0.587 * bg[1] + 0.114 * bg[2]
    print(f"  [{src_path.name}] size={w}x{h} sampled bg=({bg[0]:.1f},{bg[1]:.1f},{bg[2]:.1f}) lum={bg_lum:.1f}")

    # BFS flood fill from all image borders to find connected background pixels
    visited = bytearray(w * h)
    is_bg = bytearray(w * h)
    q: deque[tuple[int, int]] = deque()

    hard_tol = tol_bg + (10.0 if is_light_bg else 8.0)

    def push_if_bg(x: int, y: int):
        idx = y * w + x
        if visited[idx]:
            return
        visited[idx] = 1
        d = color_dist(px[x, y], bg)
        if d <= hard_tol:
            is_bg[idx] = 1
            q.append((x, y))

    for x in range(w):
        push_if_bg(x, 0)
        push_if_bg(x, h - 1)
    for y in range(h):
        push_if_bg(0, y)
        push_if_bg(w - 1, y)

    while q:
        x, y = q.popleft()
        ref = px[x, y]
        for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
            if 0 <= nx < w and 0 <= ny < h:
                idx = ny * w + nx
                if not visited[idx]:
                    c = px[nx, ny]
                    d_global = color_dist(c, bg)
                    d_local = color_dist(c, ref)
                    if d_global <= hard_tol or (d_global <= hard_tol + 18.0 and d_local <= 8.5):
                        visited[idx] = 1
                        is_bg[idx] = 1
                        q.append((nx, ny))

    # Build initial binary alpha mask (255 = foreground, 0 = background)
    mask = Image.new("L", (w, h), 255)
    mpx = mask.load()
    for y in range(h):
        row = y * w
        for x in range(w):
            if is_bg[row + x]:
                mpx[x, y] = 0

    # Slight morphological smoothing & anti-aliasing feather near silhouette border
    # Create distance band around the edge
    dilated = mask.filter(ImageFilter.MaxFilter(5))
    eroded = mask.filter(ImageFilter.MinFilter(5))
    soft = mask.filter(ImageFilter.GaussianBlur(radius=1.1))

    dpx = dilated.load()
    epx = eroded.load()
    spx = soft.load()

    rgba = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    opx = rgba.load()

    for y in range(h):
        for x in range(w):
            m = mpx[x, y]
            if epx[x, y] == 255:
                # Deep interior pixel — keep 100% crisp
                r, g, b = px[x, y]
                opx[x, y] = (r, g, b, 255)
            elif dpx[x, y] == 0:
                # Pure exterior background
                opx[x, y] = (0, 0, 0, 0)
            else:
                # Edge band: refine alpha using both soft mask & color distance from bg
                r, g, b = px[x, y]
                dist = color_dist((r, g, b), bg)
                if m == 0:
                    opx[x, y] = (0, 0, 0, 0)
                    continue
                alpha_f = spx[x, y] / 255.0
                if dist < hard_tol + feather:
                    color_alpha = max(0.0, min(1.0, (dist - (hard_tol * 0.65)) / (feather + hard_tol * 0.35)))
                    alpha_f = min(alpha_f, color_alpha)
                if alpha_f < 0.05:
                    opx[x, y] = (0, 0, 0, 0)
                else:
                    # Decontaminate edge color from background spill: C = (O - (1-a)*B) / a
                    if alpha_f < 0.96:
                        inv = 1.0 - alpha_f
                        r2 = int(max(0, min(255, (r - inv * bg[0]) / max(alpha_f, 0.25))))
                        g2 = int(max(0, min(255, (g - inv * bg[1]) / max(alpha_f, 0.25))))
                        b2 = int(max(0, min(255, (b - inv * bg[2]) / max(alpha_f, 0.25))))
                        opx[x, y] = (r2, g2, b2, int(round(alpha_f * 255)))
                    else:
                        opx[x, y] = (r, g, b, 255)

    # Also clear small enclosed background gaps inside AirPods Max headband arch!
    if "max" in src_path.name.lower():
        # Find large enclosed islands very close to bg color
        opx2 = rgba.load()
        for y in range(h):
            for x in range(w):
                r, g, b, a = opx2[x, y]
                if a > 0:
                    d = color_dist((r, g, b), bg)
                    if is_light_bg:
                        # On Midnight Max, keep dark earcups, clear bright #ECEFF4 interior gaps
                        if d < 22.0 and r > 215 and g > 218 and b > 224:
                            opx2[x, y] = (0, 0, 0, 0)
                    else:
                        # On Silver/Sky Blue Max, clear very dark #12161E interior gap between headband & cups
                        if d < 18.0 and r < 38 and g < 42 and b < 52:
                            opx2[x, y] = (0, 0, 0, 0)

    # Trim tight bounding box and optically center into square target_size canvas
    bbox = rgba.getbbox()
    if bbox:
        cropped = rgba.crop(bbox)
    else:
        cropped = rgba

    cw, ch = cropped.size
    max_dim = max(cw, ch)
    scale = (target_size * fill_ratio) / max_dim
    nw = max(1, int(round(cw * scale)))
    nh = max(1, int(round(ch * scale)))
    resized = cropped.resize((nw, nh), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (target_size, target_size), (0, 0, 0, 0))
    ox = (target_size - nw) // 2
    oy = (target_size - nh) // 2
    canvas.paste(resized, (ox, oy), resized)
    return canvas


def shift_max_color(sky_blue_rgba: Image.Image, target_hue: float, sat_scale: float = 0.85, val_scale: float = 0.96) -> Image.Image:
    """Selectively hue-shift only anodized blue pixels, preserving stainless steel arms & neutral shadows."""
    out = sky_blue_rgba.copy()
    px = out.load()
    w, h = out.size
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if a == 0:
                continue
            rf, gf, bf = r / 255.0, g / 255.0, b / 255.0
            hh, ss, vv = colorsys.rgb_to_hsv(rf, gf, bf)
            # Sky blue pixels sit around hue 0.52..0.68 with noticeable saturation
            if ss > 0.08 and 0.45 <= hh <= 0.74:
                nr, ng, nb = colorsys.hsv_to_rgb(target_hue, min(1.0, ss * sat_scale), min(1.0, vv * val_scale))
                px[x, y] = (int(nr * 255), int(ng * 255), int(nb * 255), a)
    return out


def make_closed_case_icon(size: int = 256) -> Image.Image:
    """Crisp anti-aliased studio-lit glossy white charging case thumbnail for battery rings."""
    scale = 4
    s = size * scale
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Outer case silhouette
    pad_x = int(s * 0.12)
    pad_y = int(s * 0.20)
    x0, y0, x1, y1 = pad_x, pad_y, s - pad_x, s - pad_y
    rad = int(s * 0.20)

    # Subtle layered shading gradient for realistic ceramic plastic volume
    base = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    bpx = base.load()
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([x0, y0, x1, y1], radius=rad, fill=255)
    mpx = mask.load()

    for y in range(y0, y1):
        ty = (y - y0) / max(1, (y1 - y0))
        for x in range(x0, x1):
            if mpx[x, y] == 0:
                continue
            tx = (x - x0) / max(1, (x1 - x0))
            # Soft studio key light top-left, subtle edge roll-off
            shade = 248 - int(22 * ty) - int(18 * ((tx - 0.35) ** 2 + (ty - 0.25) ** 2))
            shade = max(206, min(252, shade))
            bpx[x, y] = (shade, shade, min(255, shade + 2), 255)

    img = Image.alpha_composite(img, base)
    d = ImageDraw.Draw(img)

    # Top lid seam line
    seam_y = int(y0 + (y1 - y0) * 0.33)
    d.line([(x0 + int(s * 0.02), seam_y), (x1 - int(s * 0.02), seam_y)], fill=(195, 200, 208, 210), width=int(scale * 1.6))

    # Front magnetic thumb indent
    iw = int(s * 0.16)
    ih = int(s * 0.032)
    cx = s // 2
    d.rounded_rectangle([cx - iw // 2, seam_y - ih // 2, cx + iw // 2, seam_y + ih // 2], radius=ih // 2, fill=(214, 219, 226, 220))

    # Subtle pinpoint green status LED
    led_y = int(y0 + (y1 - y0) * 0.56)
    lr = int(scale * 3.4)
    d.ellipse([cx - lr, led_y - lr, cx + lr, led_y + lr], fill=(52, 199, 89, 255))

    # Soft outer rim border for definition on light backgrounds
    d.rounded_rectangle([x0, y0, x1, y1], radius=rad, outline=(180, 186, 196, 130), width=int(scale * 1.4))

    return img.resize((size, size), Image.Resampling.LANCZOS)


def make_glass_noise(path: Path, size: int = 256):
    rng = random.Random(42)
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    px = img.load()
    for y in range(size):
        for x in range(size):
            v = rng.randint(0, 255)
            a = rng.randint(4, 14)  # ultra subtle anti-banding noise
            px[x, y] = (v, v, v, a)
    img.save(path, "PNG")


def draw_tray_glyph(kind: str, size: int = 256) -> Image.Image:
    """Clean minimalist Apple-style glyph for multi-res .ico tray icons and app icon."""
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    s = size

    if kind == "app":
        # Rounded squircle icon with subtle dark titanium gradient + crisp white AirPods silhouette
        for y in range(s):
            t = y / max(1, s - 1)
            r = int(28 + 18 * (1 - t))
            g = int(32 + 22 * (1 - t))
            b = int(42 + 28 * (1 - t))
            d.line([(0, y), (s, y)], fill=(r, g, b, 255))
        mask = Image.new("L", (s, s), 0)
        pad = int(s * 0.06)
        ImageDraw.Draw(mask).rounded_rectangle([pad, pad, s - pad, s - pad], radius=int(s * 0.22), fill=255)
        img.putalpha(mask)
        d = ImageDraw.Draw(img)
        d.rounded_rectangle([pad, pad, s - pad, s - pad], radius=int(s * 0.22), outline=(255, 255, 255, 70), width=max(1, s // 64))
        fg = (255, 255, 255, 255)
        accent = (10, 132, 255, 255)
        # Draw twin stylized AirPods Pro silhouettes
        # Left pod
        d.ellipse([int(s * 0.20), int(s * 0.27), int(s * 0.45), int(s * 0.50)], fill=fg)
        d.rounded_rectangle([int(s * 0.24), int(s * 0.44), int(s * 0.34), int(s * 0.74)], radius=int(s * 0.05), fill=fg)
        d.rounded_rectangle([int(s * 0.27), int(s * 0.34), int(s * 0.37), int(s * 0.41)], radius=int(s * 0.03), fill=(30, 34, 44, 255))
        # Right pod
        d.ellipse([int(s * 0.55), int(s * 0.27), int(s * 0.80), int(s * 0.50)], fill=fg)
        d.rounded_rectangle([int(s * 0.66), int(s * 0.44), int(s * 0.76), int(s * 0.74)], radius=int(s * 0.05), fill=fg)
        d.rounded_rectangle([int(s * 0.63), int(s * 0.34), int(s * 0.73), int(s * 0.41)], radius=int(s * 0.03), fill=(30, 34, 44, 255))
        # Subtle blue status dot
        dot = int(s * 0.045)
        d.ellipse([s // 2 - dot, int(s * 0.79) - dot, s // 2 + dot, int(s * 0.79) + dot], fill=accent)
        return img

    fg = (255, 255, 255, 255) if kind != "disconnected" else (160, 166, 178, 220)
    hole = (0, 0, 0, 0)

    if kind in ("pro", "disconnected"):
        # Left earbud
        d.ellipse([int(s * 0.08), int(s * 0.16), int(s * 0.45), int(s * 0.52)], fill=fg)
        d.rounded_rectangle([int(s * 0.14), int(s * 0.40), int(s * 0.29), int(s * 0.86)], radius=int(s * 0.07), fill=fg)
        # Right earbud
        d.ellipse([int(s * 0.55), int(s * 0.16), int(s * 0.92), int(s * 0.52)], fill=fg)
        d.rounded_rectangle([int(s * 0.71), int(s * 0.40), int(s * 0.86), int(s * 0.86)], radius=int(s * 0.07), fill=fg)
        if kind == "disconnected":
            # Crisp diagonal slash
            d.line([(int(s * 0.14), int(s * 0.86)), (int(s * 0.86), int(s * 0.14))], fill=(255, 92, 92, 235), width=max(4, s // 14))
    elif kind == "airpods":
        # Classic long-stem AirPods
        d.ellipse([int(s * 0.12), int(s * 0.12), int(s * 0.44), int(s * 0.44)], fill=fg)
        d.rounded_rectangle([int(s * 0.16), int(s * 0.34), int(s * 0.28), int(s * 0.90)], radius=int(s * 0.06), fill=fg)
        d.ellipse([int(s * 0.56), int(s * 0.12), int(s * 0.88), int(s * 0.44)], fill=fg)
        d.rounded_rectangle([int(s * 0.72), int(s * 0.34), int(s * 0.84), int(s * 0.90)], radius=int(s * 0.06), fill=fg)
    elif kind == "max":
        # Over-ear headband + ear cups
        d.arc([int(s * 0.16), int(s * 0.14), int(s * 0.84), int(s * 0.82)], start=180, end=0, fill=fg, width=max(10, s // 11))
        d.rounded_rectangle([int(s * 0.10), int(s * 0.44), int(s * 0.32), int(s * 0.84)], radius=int(s * 0.10), fill=fg)
        d.rounded_rectangle([int(s * 0.68), int(s * 0.44), int(s * 0.90), int(s * 0.84)], radius=int(s * 0.10), fill=fg)

    return img


def save_ico(img: Image.Image, path: Path):
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128)]
    img.save(path, format="ICO", sizes=sizes)


def write_mode_svgs(icons_dir: Path):
    icons_dir.mkdir(parents=True, exist_ok=True)
    # Matching iOS 26 Control Center iconography from user reference screenshot
    svgs = {
        "mode-off.svg": """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="currentColor">
  <circle cx="12" cy="11.2" r="3.6"/>
  <path d="M5.6 19.6c0-2.6 2.85-4.3 6.4-4.3s6.4 1.7 6.4 4.3c0 .55-.45.9-1 .9H6.6c-.55 0-1-.35-1-.9z"/>
</svg>""",
        "mode-transparency.svg": """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="currentColor">
  <circle cx="12" cy="11.4" r="3.3"/>
  <path d="M6.1 19.6c0-2.4 2.65-3.95 5.9-3.95s5.9 1.55 5.9 3.95c0 .5-.4.85-.9.85H7c-.5 0-.9-.35-.9-.85z"/>
  <circle cx="6.2" cy="11.4" r="0.95"/>
  <circle cx="6.95" cy="8.45" r="0.95"/>
  <circle cx="8.9" cy="6.15" r="0.95"/>
  <circle cx="12" cy="5.2" r="0.95"/>
  <circle cx="15.1" cy="6.15" r="0.95"/>
  <circle cx="17.05" cy="8.45" r="0.95"/>
  <circle cx="17.8" cy="11.4" r="0.95"/>
  <circle cx="7.1" cy="14.15" r="0.85"/>
  <circle cx="16.9" cy="14.15" r="0.85"/>
</svg>""",
        "mode-adaptive.svg": """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="currentColor">
  <circle cx="10.8" cy="11.5" r="3.4"/>
  <path d="M4.8 19.6c0-2.45 2.7-4.0 6.0-4.0s6.0 1.55 6.0 4.0c0 .5-.4.85-.9.85H5.7c-.5 0-.9-.35-.9-.85z"/>
  <path d="M16.9 3.5l.65 1.95 1.95.65-1.95.65-.65 1.95-.65-1.95-1.95-.65 1.95-.65z"/>
  <path d="M19.8 8.3l.4 1.15 1.15.4-1.15.4-.4 1.15-.4-1.15-1.15-.4 1.15-.4z"/>
</svg>""",
        "mode-anc.svg": """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="currentColor">
  <path d="M12 4.3c-3.95 0-6.85 2.95-6.85 7.0 0 2.05.7 3.7 1.75 4.85.35.38.95.15.95-.35v-.8c0-.32-.12-.62-.33-.86-.68-.76-1.02-1.8-1.02-2.84 0-3.15 2.28-5.45 5.5-5.45s5.5 2.3 5.5 5.45c0 1.04-.34 2.08-1.02 2.84-.21.24-.33.54-.33.86v.8c0 .5.6.73.95.35 1.05-1.15 1.75-2.8 1.75-4.85 0-4.05-2.9-7.0-6.85-7.0z"/>
  <circle cx="12" cy="11.5" r="3.3"/>
  <path d="M6.1 19.6c0-2.4 2.65-3.95 5.9-3.95s5.9 1.55 5.9 3.95c0 .5-.4.85-.9.85H7c-.5 0-.9-.35-.9-.85z"/>
</svg>""",
    }
    for name, content in svgs.items():
        (icons_dir / name).write_text(content, encoding="utf-8")


def main():
    print("=== Aeris Asset Pipeline ===")
    dev = ASSETS_DIR / "Devices"
    for folder in ["AirPods1", "AirPods2", "AirPods3", "AirPods4", "AirPods4ANC", "AirPodsPro1", "AirPodsPro2", "AirPodsPro3", "AirPodsMax", "AirPodsMaxUsbC"]:
        (dev / folder).mkdir(parents=True, exist_ok=True)
    (ASSETS_DIR / "Textures").mkdir(parents=True, exist_ok=True)
    (ASSETS_DIR / "Tray").mkdir(parents=True, exist_ok=True)
    (ASSETS_DIR / "AppIcon").mkdir(parents=True, exist_ok=True)

    # 1. Earbud hero renders
    pro2 = extract_transparent_rgba(SOURCES["pro2"], tol_bg=28.0, fill_ratio=0.80)
    pro2.save(dev / "AirPodsPro2" / "hero.png")
    pro2.save(dev / "AirPodsPro1" / "hero.png")  # Shared glossy pro silhouette fallback

    pro3 = extract_transparent_rgba(SOURCES["pro3"], tol_bg=28.0, fill_ratio=0.80)
    pro3.save(dev / "AirPodsPro3" / "hero.png")

    gen4 = extract_transparent_rgba(SOURCES["gen4"], tol_bg=28.0, fill_ratio=0.78)
    gen4.save(dev / "AirPods4" / "hero.png")
    gen4.save(dev / "AirPods4ANC" / "hero.png")

    gen3 = extract_transparent_rgba(SOURCES["gen3"], tol_bg=28.0, fill_ratio=0.78)
    gen3.save(dev / "AirPods3" / "hero.png")

    gen12 = extract_transparent_rgba(SOURCES["gen12"], tol_bg=28.0, fill_ratio=0.78)
    gen12.save(dev / "AirPods1" / "hero.png")
    gen12.save(dev / "AirPods2" / "hero.png")

    # 2. AirPods Max color lineup
    max_midnight = extract_transparent_rgba(SOURCES["max_midnight"], tol_bg=30.0, feather=22.0, fill_ratio=0.84, is_light_bg=True)
    max_silver = extract_transparent_rgba(SOURCES["max_silver"], tol_bg=28.0, feather=20.0, fill_ratio=0.84)
    max_sky = extract_transparent_rgba(SOURCES["max_sky_blue"], tol_bg=30.0, feather=22.0, fill_ratio=0.84)

    max_green = shift_max_color(max_sky, target_hue=0.33, sat_scale=0.68, val_scale=0.92)
    max_pink = shift_max_color(max_sky, target_hue=0.97, sat_scale=0.82, val_scale=0.96)
    max_purple = shift_max_color(max_sky, target_hue=0.76, sat_scale=0.62, val_scale=0.95)
    max_orange = shift_max_color(max_sky, target_hue=0.06, sat_scale=0.88, val_scale=0.98)

    for folder in ["AirPodsMax", "AirPodsMaxUsbC"]:
        max_midnight.save(dev / folder / "hero.png")
        max_midnight.save(dev / folder / "hero-midnight.png")
        max_midnight.save(dev / folder / "hero-space-gray.png")
        max_silver.save(dev / folder / "hero-silver.png")
        max_silver.save(dev / folder / "hero-starlight.png")
        max_sky.save(dev / folder / "hero-sky-blue.png")
        max_sky.save(dev / folder / "hero-blue.png")
        max_green.save(dev / folder / "hero-green.png")
        max_pink.save(dev / folder / "hero-pink.png")
        max_purple.save(dev / folder / "hero-purple.png")
        max_orange.save(dev / folder / "hero-orange.png")

    # 3. Battery ring component thumbnails (256x256 RGBA)
    left_full = extract_transparent_rgba(SOURCES["left_bud"], tol_bg=28.0, target_size=256, fill_ratio=0.82)
    right_full = ImageOps.mirror(left_full)
    case_thumb = make_closed_case_icon(256)

    for folder in ["AirPods1", "AirPods2", "AirPods3", "AirPods4", "AirPods4ANC", "AirPodsPro1", "AirPodsPro2", "AirPodsPro3"]:
        left_full.save(dev / folder / "left.png")
        right_full.save(dev / folder / "right.png")
        case_thumb.save(dev / folder / "case.png")

    # 4. Subtle Liquid Glass anti-banding noise texture
    make_glass_noise(ASSETS_DIR / "Textures" / "glass-noise.png")

    # 5. Multi-res .ico tray icons and main Aeris.ico
    save_ico(draw_tray_glyph("pro", 256), ASSETS_DIR / "Tray" / "tray-pro.ico")
    save_ico(draw_tray_glyph("airpods", 256), ASSETS_DIR / "Tray" / "tray-airpods.ico")
    save_ico(draw_tray_glyph("max", 256), ASSETS_DIR / "Tray" / "tray-max.ico")
    save_ico(draw_tray_glyph("disconnected", 256), ASSETS_DIR / "Tray" / "tray-disconnected.ico")
    save_ico(draw_tray_glyph("app", 256), ASSETS_DIR / "AppIcon" / "Aeris.ico")

    # 6. Apple-faithful mode SVGs
    write_mode_svgs(ASSETS_DIR / "Icons")

    # 7. Save quick checkerboard preview sheet so we can visually inspect alpha quality!
    preview = Image.new("RGB", (1024, 512), (48, 52, 62))
    pd = ImageDraw.Draw(preview)
    tile = 32
    for yy in range(0, 512, tile):
        for xx in range(0, 1024, tile):
            c = (72, 76, 86) if ((xx // tile + yy // tile) % 2 == 0) else (44, 48, 58)
            pd.rectangle([xx, yy, xx + tile, yy + tile], fill=c)

    items = [
        (pro2, 0, 0), (pro3, 256, 0), (gen4, 512, 0), (gen12, 768, 0),
        (max_midnight, 0, 256), (max_silver, 256, 256), (max_sky, 512, 256), (left_full, 768, 256),
    ]
    for im, px0, py0 in items:
        t = im.resize((256, 256), Image.Resampling.LANCZOS)
        preview.paste(t, (px0, py0), t)
    preview.save(ARTIFACTS / "scratch" / "assets_alpha_preview.png") if (ARTIFACTS / "scratch").exists() or not (ARTIFACTS / "scratch").mkdir(parents=True, exist_ok=True) else None
    print("=== Asset Pipeline Complete! ===")


if __name__ == "__main__":
    main()

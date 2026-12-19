#!/usr/bin/env python3
"""
Aeris App Icon Generator (macOS Tahoe / iOS 26 Liquid Glass aesthetic).

Renders a crisp 1024x1024 supersampled squircle icon with:
- Continuous superellipse squircle mask (exponent 4.6)
- Deep sapphire-to-cyan-indigo luminous glass gradient + subtle radial aura
- Overhead specular glass reflection arc and directional rim border
- Sculpted twin AirPods Pro silhouettes with realistic stem contour,
  acoustic mesh vents, subtle ear-tip highlight, and soft studio drop shadow
- Exports:
    * src/Aeris.App/Assets/AppIcon/Aeris.ico  (16, 24, 32, 48, 64, 128, 256 px)
    * src/Aeris.App/Assets/AppIcon/Aeris.png  (512x512 RGBA PNG for UI & docs)
"""

from __future__ import annotations

import math
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFilter

WORKSPACE = Path(__file__).resolve().parent.parent
APP_ICON_DIR = WORKSPACE / "src" / "Aeris.App" / "Assets" / "AppIcon"


def clamp(v: float, lo: float = 0.0, hi: float = 255.0) -> int:
    return int(max(lo, min(hi, round(v))))


def lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def smoothstep(edge0: float, edge1: float, x: float) -> float:
    if edge1 == edge0:
        return 0.0 if x < edge0 else 1.0
    t = max(0.0, min(1.0, (x - edge0) / (edge1 - edge0)))
    return t * t * (3.0 - 2.0 * t)


def make_squircle_mask(size: int, margin: float = 0.055, exponent: float = 4.6) -> Image.Image:
    """Anti-aliased continuous macOS squircle mask."""
    mask = Image.new("L", (size, size), 0)
    px = mask.load()
    half = size * 0.5
    radius = half * (1.0 - margin * 2.0)
    aa = 1.6 / radius

    for y in range(size):
        ny = abs((y + 0.5 - half) / radius)
        ny_p = ny ** exponent
        for x in range(size):
            nx = abs((x + 0.5 - half) / radius)
            d = (nx ** exponent + ny_p) ** (1.0 / exponent)
            if d <= 1.0 - aa:
                px[x, y] = 255
            elif d >= 1.0 + aa:
                px[x, y] = 0
            else:
                a = 1.0 - smoothstep(1.0 - aa, 1.0 + aa, d)
                px[x, y] = clamp(a * 255.0)
    return mask


def render_glass_background(size: int, mask: Image.Image) -> Image.Image:
    """Luminous deep sapphire-to-sky Liquid Glass squircle base with directional rim."""
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    px = img.load()
    mpx = mask.load()

    half = size * 0.5
    radius = half * (1.0 - 0.055 * 2.0)
    exp = 4.6

    for y in range(size):
        fy = y / (size - 1)
        ny = (y + 0.5 - half) / radius
        ny_p = abs(ny) ** exp
        for x in range(size):
            alpha = mpx[x, y]
            if alpha == 0:
                continue

            fx = x / (size - 1)
            nx = (x + 0.5 - half) / radius

            # Rich multi-stop Apple sapphire / ocean-glass gradient
            # Top-left bright cyan-azure -> mid Apple system blue -> bottom deep indigo-slate
            diag = 0.42 * fx + 0.58 * fy
            if diag < 0.52:
                t = diag / 0.52
                r = lerp(38.0, 10.0, t)
                g = lerp(178.0, 118.0, t)
                b = lerp(255.0, 250.0, t)
            else:
                t = (diag - 0.52) / 0.48
                r = lerp(10.0, 14.0, t)
                g = lerp(118.0, 42.0, t)
                b = lerp(250.0, 142.0, t)

            # Soft upper-center luminous studio aura behind AirPods
            dx_a = (fx - 0.50) * 1.15
            dy_a = (fy - 0.36) * 1.25
            dist_a = math.sqrt(dx_a * dx_a + dy_a * dy_a)
            aura = max(0.0, 1.0 - smoothstep(0.0, 0.58, dist_a))
            r += aura * 44.0
            g += aura * 64.0
            b += aura * 52.0

            # Secondary cool teal refraction caustics bottom-right
            dx_c = (fx - 0.78) * 1.3
            dy_c = (fy - 0.80) * 1.3
            dist_c = math.sqrt(dx_c * dx_c + dy_c * dy_c)
            caustic = max(0.0, 1.0 - smoothstep(0.0, 0.45, dist_c))
            r += caustic * 12.0
            g += caustic * 56.0
            b += caustic * 78.0

            # Curved overhead glass sheen (top 38% liquid glass specular lens)
            sheen_curve = 0.34 + 0.08 * math.cos((fx - 0.5) * math.pi * 1.6)
            if fy < sheen_curve:
                sheen_t = 1.0 - smoothstep(0.04, sheen_curve, fy)
                sheen_strength = sheen_t * 0.24
                r = lerp(r, 255.0, sheen_strength)
                g = lerp(g, 255.0, sheen_strength)
                b = lerp(b, 255.0, sheen_strength)

            # Subtle inner specular glass rim along squircle edge
            d = (abs(nx) ** exp + ny_p) ** (1.0 / exp)
            if d > 0.90:
                rim_band = smoothstep(0.915, 0.975, d) * (1.0 - smoothstep(0.985, 1.01, d))
                # Brighter top rim, softer bottom rim
                dir_weight = 0.62 if fy < 0.45 else (0.18 if fy < 0.78 else 0.36)
                rim = rim_band * dir_weight
                r = lerp(r, 255.0, rim)
                g = lerp(g, 255.0, rim)
                b = lerp(b, 255.0, rim)

            px[x, y] = (clamp(r), clamp(g), clamp(b), alpha)

    return img


def draw_airpods_pro_glyph(size: int) -> Image.Image:
    """
    Draws crisp, sculpted twin AirPods Pro earbuds with subtle ceramic shading,
    acoustic mesh details, and centered delicate acoustic waves.
    Rendered at full 1024x1024 with smooth anti-aliased layering.
    """
    layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    s = float(size)

    # 1. Subtle translucent acoustic wave arcs behind earbuds (Liquid Glass depth)
    waves = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    wd = ImageDraw.Draw(waves)
    cx, cy = s * 0.50, s * 0.30
    for idx, (rad, a_val, width_f) in enumerate([(0.16, 48, 0.012), (0.24, 34, 0.010), (0.32, 22, 0.008)]):
        r_px = s * rad
        box = [cx - r_px, cy - r_px, cx + r_px, cy + r_px]
        wd.arc(box, start=212, end=328, fill=(255, 255, 255, a_val), width=max(2, int(s * width_f)))
    waves = waves.filter(ImageFilter.GaussianBlur(radius=s * 0.003))
    layer = Image.alpha_composite(layer, waves)

    # 2. Build a single crisp Left AirPod Pro silhouette on a clean canvas, then mirror for Right
    left_pod = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ld = ImageDraw.Draw(left_pod)

    # Outer silhouette mask of Left AirPod Pro
    pod_mask = Image.new("L", (size, size), 0)
    md = ImageDraw.Draw(pod_mask)

    # Soft angled stem (slightly tilted inward like real AirPods Pro)
    stem_pts = [
        (s * 0.285, s * 0.445),
        (s * 0.370, s * 0.445),
        (s * 0.388, s * 0.725),
        (s * 0.308, s * 0.725),
    ]
    md.polygon(stem_pts, fill=255)
    # Rounded bottom tip of stem
    md.ellipse([s * 0.308, s * 0.688, s * 0.388, s * 0.760], fill=255)

    # Sculpted rounded head housing
    md.ellipse([s * 0.215, s * 0.265, s * 0.445, s * 0.495], fill=255)
    # Smooth bridge between head and stem
    md.ellipse([s * 0.265, s * 0.390, s * 0.395, s * 0.515], fill=255)
    # Soft silicone ear-tip bulb facing outward-left
    md.ellipse([s * 0.172, s * 0.305, s * 0.285, s * 0.455], fill=255)

    # Slight smoothing + crisp re-threshold for silk-smooth curves
    pod_mask = pod_mask.filter(ImageFilter.GaussianBlur(radius=s * 0.004))

    # Fill ceramic white gradient (pure snow white top-left -> cool pearl silver bottom-right)
    ceramic = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    cpx = ceramic.load()
    mpx = pod_mask.load()
    for y in range(int(s * 0.24), int(s * 0.78)):
        fy = (y - s * 0.25) / (s * 0.52)
        for x in range(int(s * 0.15), int(s * 0.47)):
            a = mpx[x, y]
            if a == 0:
                continue
            fx = (x - s * 0.17) / (s * 0.28)
            shade = max(0.0, min(1.0, 0.35 * fx + 0.65 * fy))
            r = lerp(255.0, 224.0, shade)
            g = lerp(255.0, 232.0, shade)
            b = lerp(255.0, 245.0, shade)
            cpx[x, y] = (clamp(r), clamp(g), clamp(b), a)

    left_pod = Image.alpha_composite(left_pod, ceramic)

    # Sculpted details on Left AirPod Pro (translucent silicone seam + dark acoustic grille + glossy highlight)
    det = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    dd = ImageDraw.Draw(det)

    # Silicone ear-tip subtle collar shadow
    dd.arc([s * 0.215, s * 0.302, s * 0.295, s * 0.458], start=105, end=255, fill=(135, 152, 178, 125), width=max(2, int(s * 0.008)))

    # Iconic dark acoustic vent pill on upper housing
    dd.rounded_rectangle(
        [s * 0.312, s * 0.335, s * 0.382, s * 0.398],
        radius=s * 0.030,
        fill=(24, 38, 66, 215),
    )

    # Subtle force-sensor indent line on stem
    dd.rounded_rectangle(
        [s * 0.340, s * 0.545, s * 0.362, s * 0.635],
        radius=s * 0.011,
        fill=(165, 182, 208, 120),
    )

    # Glossy ceramic top highlight on housing
    hl = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    hd = ImageDraw.Draw(hl)
    hd.ellipse([s * 0.258, s * 0.284, s * 0.382, s * 0.330], fill=(255, 255, 255, 145))
    hl = hl.filter(ImageFilter.GaussianBlur(radius=s * 0.008))

    # Clip details to pod silhouette
    det = Image.alpha_composite(det, hl)
    det_alpha = ImageChops.multiply(det.getchannel("A"), pod_mask)
    det.putalpha(det_alpha)
    left_pod = Image.alpha_composite(left_pod, det)

    # Mirror for Right AirPod Pro
    right_pod = left_pod.transpose(Image.Transpose.FLIP_LEFT_RIGHT)

    # Combine both earbuds
    both = Image.alpha_composite(left_pod, right_pod)

    # Soft studio contact drop shadow underneath earbuds
    shadow_alpha = both.getchannel("A").filter(ImageFilter.GaussianBlur(radius=s * 0.024))
    shadow = Image.new("RGBA", (size, size), (6, 18, 48, 0))
    scaled_shadow = shadow_alpha.point(lambda a: int(a * 0.42))
    shadow.putalpha(scaled_shadow)
    shadow_shifted = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    shadow_shifted.paste(shadow, (0, int(s * 0.026)))

    layer = Image.alpha_composite(layer, shadow_shifted)
    layer = Image.alpha_composite(layer, both)
    return layer


def generate() -> None:
    APP_ICON_DIR.mkdir(parents=True, exist_ok=True)
    size = 1024

    print("Rendering 1024x1024 Liquid Glass squircle mask...")
    mask = make_squircle_mask(size)

    print("Rendering luminous sapphire Liquid Glass backdrop...")
    bg = render_glass_background(size, mask)

    print("Rendering sculpted AirPods Pro glyph + acoustic waves...")
    glyph = draw_airpods_pro_glyph(size)

    # Composite and clip cleanly to squircle mask
    composite = Image.alpha_composite(bg, glyph)
    final_alpha = ImageChops.multiply(composite.getchannel("A"), mask)
    composite.putalpha(final_alpha)

    # Subtle outer drop shadow around the squircle (fits within 5.5% margin)
    outer_shadow = Image.new("RGBA", (size, size), (4, 12, 32, 0))
    sh_alpha = mask.filter(ImageFilter.GaussianBlur(radius=size * 0.018)).point(lambda a: int(a * 0.28))
    outer_shadow.putalpha(sh_alpha)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.paste(outer_shadow, (0, int(size * 0.012)), outer_shadow)
    canvas = Image.alpha_composite(canvas, composite)

    png_path = APP_ICON_DIR / "Aeris.png"
    ico_path = APP_ICON_DIR / "Aeris.ico"

    png_512 = canvas.resize((512, 512), Image.Resampling.LANCZOS)
    png_512.save(png_path, format="PNG", optimize=True)

    ico_sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    canvas.save(ico_path, format="ICO", sizes=ico_sizes)

    print(f"Saved {png_path} ({png_path.stat().st_size} bytes, 512x512 RGBA)")
    print(f"Saved {ico_path} ({ico_path.stat().st_size} bytes, sizes={ico_sizes})")


if __name__ == "__main__":
    generate()

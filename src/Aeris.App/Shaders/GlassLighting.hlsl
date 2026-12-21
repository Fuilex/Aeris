// Aeris Liquid Glass — Minimalist Flat iOS 26 / iOS 27 Optical Edge Lighting
// Zero 3D pillow bevel, zero top glare bar, zero bottom dark bar, zero chrome.
// Produces ONLY the signature flat-sheet razor-thin (~1.15 DIP) dual-diagonal luminous edge
// (top-left + bottom-right crisp specular arcs fading smoothly on opposite sides) plus
// subtle cursor-side edge illumination and static anti-banding grain.

#ifndef AERIS_GLASS_LIGHTING_HLSL
#define AERIS_GLASS_LIGHTING_HLSL

// Deterministic Interleaved Gradient Noise (static per pixel — never flickers)
float StaticInterleavedGrain(float2 pixelPos)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    float n = frac(magic.z * frac(dot(pixelPos, magic.xy)));
    return (n - 0.5) * 2.0;
}

struct GlassLightResult
{
    float3 Rim;
};

GlassLightResult ComputeGlassLighting(
    float3 normal,
    float signedDist,
    float2 localNorm,        // [-1, 1] across element width/height
    float2 cursorNorm,       // [-1, 1] damped cursor position relative to element
    float cursorProximity,   // [0, 1] smooth proximity weight
    float rimWidthDip,
    float reflectionStrength,
    float isDarkTheme,
    float3 tintColor,
    float tintAlpha,
    float3 ambientTint)
{
    GlassLightResult res;

    // Razor-thin outer rim strictly on the perimeter (zero thick bevel, zero inner shadow!)
    float inset = max(0.0, -signedDist);
    float rimW = max(0.75, rimWidthDip);
    float rimMask = 1.0 - smoothstep(0.0, rimW, inset);

    // Outward 2D perimeter normal from SDF gradient (falls back cleanly if flat interior)
    float nLen = length(normal.xy);
    float2 edgeNormal2D = (nLen > 1e-4) ? (normal.xy / nLen) : normalize(localNorm + float2(1e-5, 1e-5));

    // Signature iOS 26 / iOS 27 dual-diagonal catchlight:
    // Crisp luminous arc on Top-Left AND Bottom-Right; softly fades out on Top-Right and Bottom-Left.
    float2 diagDir = normalize(float2(-0.64, -0.77));
    float d = dot(edgeNormal2D, diagDir);
    float topLeftArc     = pow(saturate( d), 2.1) * 0.72;
    float bottomRightArc = pow(saturate(-d), 2.3) * 0.54;
    float baseHairline   = 0.085;

    // Gentle cursor-side rim accent strictly along the 1px border (never a blob inside!)
    float cursorEdgeBoost = 0.0;
    if (cursorProximity > 0.001)
    {
        float2 toCursor = cursorNorm - localNorm;
        float dist2 = dot(toCursor, toCursor);
        cursorEdgeBoost = exp(-dist2 * 3.2) * cursorProximity * 0.28;
    }

    // For colored pills (e.g. blue accent capsule), tint the crisp rim with a bright pastel accent
    // instead of harsh grey chrome; for neutral clear glass, keep pure crisp white.
    float3 pastelAccent = saturate(lerp(tintColor, float3(1.0, 1.0, 1.0), 0.62));
    float colorTintWeight = saturate(tintAlpha * 0.65);
    float3 rimColor = lerp(lerp(float3(1.0, 1.0, 1.0), ambientTint, 0.12), pastelAccent, colorTintWeight);

    float themeScale = lerp(0.82, 1.0, isDarkTheme);
    float rimIntensity = rimMask * (baseHairline + topLeftArc + bottomRightArc + cursorEdgeBoost) * reflectionStrength * themeScale;
    res.Rim = rimColor * rimIntensity;

    return res;
}

#endif // AERIS_GLASS_LIGHTING_HLSL

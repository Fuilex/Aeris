// Aeris Liquid Glass — Apple iOS 26 / iOS 27 Optical Glass Lighting
// Authentic thin-glass hairline specular rim (top-left primary + subtle bottom-right counter-glint),
// edge-only grazing specular (never plastic blobs in the flat center), damped cursor rim sheen,
// and static deterministic anti-banding grain.

#ifndef AERIS_GLASS_LIGHTING_HLSL
#define AERIS_GLASS_LIGHTING_HLSL

float FresnelSchlick(float cosTheta, float ior)
{
    float r0 = (ior - 1.0) / (ior + 1.0);
    float f0 = r0 * r0;
    float m = saturate(1.0 - cosTheta);
    float m2 = m * m;
    return f0 + (1.0 - f0) * (m2 * m2 * m);
}

// Deterministic Interleaved Gradient Noise (static per pixel — never flickers)
float StaticInterleavedGrain(float2 pixelPos)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    float n = frac(magic.z * frac(dot(pixelPos, magic.xy)));
    return (n - 0.5) * 2.0;
}

struct GlassLightResult
{
    float3 Specular;
    float3 Rim;
    float3 InnerBounce;
    float Fresnel;
};

GlassLightResult ComputeGlassLighting(
    float3 normal,
    float signedDist,
    float2 localNorm,        // [-1, 1] across element width/height
    float2 cursorNorm,       // [-1, 1] damped cursor position relative to element
    float cursorProximity,   // [0, 1] smooth proximity weight
    float ior,
    float rimWidthDip,
    float reflectionStrength,
    float isDarkTheme,
    float3 ambientTint)
{
    GlassLightResult res;
    const float3 viewDir = float3(0.0, 0.0, 1.0);

    float ndotv = saturate(dot(normal, viewDir));
    res.Fresnel = FresnelSchlick(ndotv, ior);

    // Subtle overhead studio key light (upper-left) gently biased toward damped cursor
    float3 keyLightDir = normalize(float3(-0.46, -0.74, 0.49));
    float3 cursorLightDir = normalize(float3(
        clamp(cursorNorm.x - localNorm.x, -1.4, 1.4) * 0.48,
        clamp(cursorNorm.y - localNorm.y, -1.4, 1.4) * 0.48,
        0.86));
    float3 activeLightDir = normalize(lerp(keyLightDir, cursorLightDir, cursorProximity * 0.30));

    // Edge-confined grazing specular ONLY along curved bevel shoulders (zero plastic spot in flat center!)
    float curvature = saturate(length(normal.xy) * 1.55);
    float edgeMask = curvature * curvature;

    float3 halfKey = normalize(activeLightDir + viewDir);
    float ndothKey = saturate(dot(normal, halfKey));
    float shoulderSpec = pow(ndothKey, 40.0) * 0.24 * edgeMask;

    float3 halfCursor = normalize(cursorLightDir + viewDir);
    float cursorGrazing = pow(saturate(dot(normal, halfCursor)), 26.0) * cursorProximity * 0.14 * edgeMask;

    // Ultra-delicate iOS 26 top-surface vertical sheen (airy clarity, not a hard stripe)
    float topSheen = smoothstep(0.35, -0.95, localNorm.y) * (isDarkTheme > 0.5 ? 0.055 : 0.11);

    float3 lightColor = lerp(float3(1.0, 1.0, 1.0), ambientTint, 0.18);
    res.Specular = lightColor * ((shoulderSpec + cursorGrazing + topSheen) * reflectionStrength);

    // Authentic iOS 26 / iOS 27 dual-diagonal hairline specular rim:
    // razor-thin (~0.75-1.0 DIP), crisp top-left catchlight + subtle bottom-right counter-glint,
    // calm transparent sides (never a thick uniform white border!).
    float inset = max(0.0, -signedDist);
    float rimW = max(0.55, rimWidthDip);
    float rimMask = 1.0 - smoothstep(0.0, rimW, inset);

    float2 edgeNormal2D = (length(normal.xy) > 1e-4) ? normalize(normal.xy) : float2(0.0, -1.0);
    float2 diagDir = normalize(float2(-0.52, -0.85));
    float diagDot = dot(edgeNormal2D, diagDir);

    // Primary top-left highlight + delicate secondary bottom-right glass catchlight
    float topLeftRim = pow(saturate(diagDot * 0.5 + 0.5), 2.2) * 0.42;
    float bottomRightRim = pow(saturate(-diagDot * 0.5 + 0.5), 3.4) * 0.18;

    // Gentle cursor-side rim illumination (feels tactile without creating a spotlight blob)
    float cursorEdgeBoost = 0.0;
    if (cursorProximity > 0.001)
    {
        float2 toCursor = cursorNorm - localNorm;
        float dist2 = dot(toCursor, toCursor);
        cursorEdgeBoost = exp(-dist2 * 2.8) * cursorProximity * 0.22;
    }

    float baseRim = isDarkTheme > 0.5 ? 0.065 : 0.10;
    float rimIntensity = rimMask * (baseRim + topLeftRim + bottomRightRim + cursorEdgeBoost) * reflectionStrength;
    rimIntensity *= lerp(0.75, 1.0, isDarkTheme);
    res.Rim = lightColor * rimIntensity;

    // Whisper-soft internal bottom edge bounce (barely perceptible depth cue, zero milky bevel)
    float innerBand = smoothstep(rimW * 0.8, rimW * 2.2, inset)
                    * (1.0 - smoothstep(rimW * 2.2, rimW * 4.5, inset));
    float bottomWeight = saturate(edgeNormal2D.y * 0.65 + 0.20);
    res.InnerBounce = lerp(ambientTint, float3(0.95, 0.98, 1.0), 0.6)
                    * (innerBand * bottomWeight * 0.045 * reflectionStrength);

    return res;
}

#endif // AERIS_GLASS_LIGHTING_HLSL

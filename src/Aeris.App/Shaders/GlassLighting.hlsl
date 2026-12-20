// Aeris Liquid Glass — Physically Motivated Glass Lighting, Fresnel & Micro-Grain
// Computes Fresnel-Schlick edge reflectance, directional + cursor-reactive specular highlights,
// anisotropic outer bevel rim, subtle bottom/side inner reflection, and static anti-banding grain.

#ifndef AERIS_GLASS_LIGHTING_HLSL
#define AERIS_GLASS_LIGHTING_HLSL

// Fresnel-Schlick reflectance for dielectric glass (F0 = ((n-1)/(n+1))^2 ~ 0.035 for IOR 1.45)
float FresnelSchlick(float cosTheta, float ior)
{
    float r0 = (ior - 1.0) / (ior + 1.0);
    float f0 = r0 * r0;
    float m = saturate(1.0 - cosTheta);
    float m2 = m * m;
    return f0 + (1.0 - f0) * (m2 * m2 * m);
}

// Deterministic Interleaved Gradient Noise (static per pixel — never flickers per frame)
float StaticInterleavedGrain(float2 pixelPos)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    float n = frac(magic.z * frac(dot(pixelPos, magic.xy)));
    return (n - 0.5) * 2.0; // [-1, 1]
}

struct GlassLightResult
{
    float3 Specular;
    float3 Rim;
    float3 InnerBounce;
    float Fresnel;
};

// Computes all optical lighting layers from surface normal, SDF distance, virtual light direction,
// and smoothed normalized cursor position relative to the glass element.
GlassLightResult ComputeGlassLighting(
    float3 normal,
    float signedDist,
    float2 localNorm,        // [-1, 1] across element width/height
    float2 cursorNorm,       // [-1, 1] damped cursor position relative to element
    float cursorProximity,   // [0, 1] smooth proximity weight (0 when cursor far away)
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

    // Primary overhead studio key light (upper-left brighter, lower-right subtler — Apple HIG direction)
    float3 keyLightDir = normalize(float3(-0.42, -0.68, 0.60));

    // Dynamic light gently pulled toward damped cursor vector (subtle reflection shift, NEVER a spotlight blob)
    float3 cursorLightDir = normalize(float3(
        clamp(cursorNorm.x - localNorm.x, -1.6, 1.6) * 0.55,
        clamp(cursorNorm.y - localNorm.y, -1.6, 1.6) * 0.55,
        0.82));
    float3 activeLightDir = normalize(lerp(keyLightDir, cursorLightDir, cursorProximity * 0.36));

    // Specular highlight along curved glass shoulders (narrow Blinn-Phong + broad soft sheen)
    float3 halfKey = normalize(activeLightDir + viewDir);
    float ndothKey = saturate(dot(normal, halfKey));
    float tightSpec = pow(ndothKey, 56.0) * 0.55;
    float broadSheen = pow(ndothKey, 12.0) * 0.14;

    // Secondary subtle cursor-reactive specular grazing on curved bevel near cursor
    float3 halfCursor = normalize(cursorLightDir + viewDir);
    float cursorGrazing = pow(saturate(dot(normal, halfCursor)), 28.0) * cursorProximity * 0.28;

    // Edge curvature mask: specular concentrates naturally on curved rim rather than flat center
    float curvature = saturate(length(normal.xy) * 1.45);
    float specEnergy = (tightSpec + broadSheen * curvature + cursorGrazing * curvature) * reflectionStrength;
    float3 lightColor = lerp(float3(1.0, 1.0, 1.0), ambientTint, 0.22);
    res.Specular = lightColor * specEnergy;

    // Anisotropic thin outer rim (0.6 .. 1.4 DIP): bright on top-left facing light, muted on bottom-right
    float inset = max(0.0, -signedDist);
    float rimMask = 1.0 - smoothstep(0.0, max(0.55, rimWidthDip), inset);

    float2 edgeNormal2D = (length(normal.xy) > 1e-4) ? normalize(normal.xy) : float2(0.0, -1.0);
    float directionalBias = saturate(dot(edgeNormal2D, normalize(activeLightDir.xy)) * 0.5 + 0.5);

    // Subtle localized light concentration along the rim facing the cursor
    float cursorEdgeBoost = 0.0;
    if (cursorProximity > 0.001)
    {
        float2 toCursor = cursorNorm - localNorm;
        float distToCursor = length(toCursor);
        float rimProximity = exp(-distToCursor * distToCursor * 2.4);
        cursorEdgeBoost = rimProximity * cursorProximity * 0.34;
    }

    // Top-left stronger, bottom-right dimmer (never uniform white border!)
    float rimIntensity = rimMask * (0.14 + 0.58 * pow(directionalBias, 1.45) + cursorEdgeBoost) * reflectionStrength;
    rimIntensity *= lerp(0.82, 1.0, isDarkTheme);
    res.Rim = lightColor * rimIntensity;

    // Delicate inner bounce reflection along lower & side curved edges (internal total reflection cue)
    float innerBand = smoothstep(rimWidthDip * 0.6, rimWidthDip * 2.8, inset)
                    * (1.0 - smoothstep(rimWidthDip * 2.8, rimWidthDip * 6.5, inset));
    float bottomSideWeight = saturate(edgeNormal2D.y * 0.55 + abs(edgeNormal2D.x) * 0.28 + 0.15);
    res.InnerBounce = lerp(ambientTint, float3(0.92, 0.96, 1.0), 0.5)
                    * (innerBand * bottomSideWeight * 0.12 * reflectionStrength);

    return res;
}

#endif // AERIS_GLASS_LIGHTING_HLSL

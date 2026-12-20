// Aeris Liquid Glass — Physically Motivated Optical Refraction & Micro-Dispersion
// Evaluates Snell's law refraction across the air -> glass interface, computes physical UV
// displacement scaled to viewport DIP dimensions, and applies optional subtle chromatic dispersion.

#ifndef AERIS_GLASS_REFRACTION_HLSL
#define AERIS_GLASS_REFRACTION_HLSL

// Computes UV offset in normalized viewport coordinates [0..1] from 3D surface normal and glass parameters.
// - normal: unit outward surface normal (+z points toward viewer)
// - ior: index of refraction (1.35 .. 1.50 for optical borosilicate / crown glass)
// - thicknessDip: local virtual thickness of glass slab in DIP
// - maxOffsetDip: hard physical clamp in DIP to prevent excessive warping
// - invViewportDip: 1.0 / viewportSizeInDip
float2 ComputeRefractionOffsetUV(
    float3 normal,
    float ior,
    float thicknessDip,
    float maxOffsetDip,
    float2 invViewportDip)
{
    // Incident view ray travelling from viewer (-z) into glass surface
    const float3 viewIncident = float3(0.0, 0.0, -1.0);
    float eta = 1.0 / max(1.01, ior);

    // Snell's law: refract(I, N, eta)
    float3 refracted = refract(viewIncident, normal, eta);

    // Project refracted ray through glass slab of virtual thickness back to background plane (z = -thickness)
    float denom = min(-0.25, refracted.z);
    float2 dipOffset = (refracted.xy / (-denom)) * thicknessDip;

    // Soft-saturate displacement magnitude smoothly to maxOffsetDip (no harsh clipping discontinuity)
    float len = length(dipOffset);
    if (len > 1e-4)
    {
        float clampedLen = maxOffsetDip * tanh(len / max(0.001, maxOffsetDip));
        dipOffset *= (clampedLen / len);
    }

    return dipOffset * invViewportDip;
}

// Samples background scene (sharp and optionally blurred) with physical refraction and micro chromatic dispersion.
// Chromatic dispersion (0.2 .. 0.6 px) is strictly localized to steep curved edges so text/lines never show rainbow halos.
float4 SampleRefractedScene(
    Texture2D sceneSharp,
    Texture2D sceneBlurred,
    SamplerState linearClamp,
    float2 baseUV,
    float2 refractOffsetUV,
    float edgeCurvatureFactor,
    float roughness,
    float dispersionPx,
    float2 invViewportPx,
    float enableRefraction,
    float enableBlur)
{
    float2 offset = refractOffsetUV * enableRefraction;
    float2 uvG = saturate(baseUV + offset);

    // Micro chromatic dispersion strictly proportional to edge slope and refraction magnitude
    float2 dispDir = (length(offset) > 1e-6) ? normalize(offset) : float2(0.0, 0.0);
    float dispMag = dispersionPx * edgeCurvatureFactor * enableRefraction;
    float2 dispUV = dispDir * (dispMag * invViewportPx);

    float2 uvR = saturate(uvG + dispUV);
    float2 uvB = saturate(uvG - dispUV);

    float4 sharpSample;
    if (dispMag > 0.05)
    {
        float r = sceneSharp.Sample(linearClamp, uvR).r;
        float4 g = sceneSharp.Sample(linearClamp, uvG);
        float b = sceneSharp.Sample(linearClamp, uvB).b;
        sharpSample = float4(r, g.g, b, g.a);
    }
    else
    {
        sharpSample = sceneSharp.Sample(linearClamp, uvG);
    }

    if (enableBlur <= 0.001 || roughness <= 0.001)
    {
        return sharpSample;
    }

    float4 blurSample;
    if (dispMag > 0.05)
    {
        float r = sceneBlurred.Sample(linearClamp, uvR).r;
        float4 g = sceneBlurred.Sample(linearClamp, uvG);
        float b = sceneBlurred.Sample(linearClamp, uvB).b;
        blurSample = float4(r, g.g, b, g.a);
    }
    else
    {
        blurSample = sceneBlurred.Sample(linearClamp, uvG);
    }

    float blurMix = saturate(roughness * enableBlur);
    return lerp(sharpSample, blurSample, blurMix);
}

#endif // AERIS_GLASS_REFRACTION_HLSL

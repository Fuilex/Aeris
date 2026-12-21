// Aeris Liquid Glass — Minimalist Flat iOS 26 / iOS 27 Optical Glass Shader (SM5.0)
// Flat, crystal-clean interior with edge-localized Snell optical refraction and razor-thin
// dual-diagonal specular rim. Zero 3D convexity, zero top glare bar, zero bottom shadow bar.

#include "RoundedRectangleSDF.hlsl"
#include "GlassRefraction.hlsl"
#include "GlassLighting.hlsl"

Texture2D g_SceneSharp   : register(t0);
Texture2D g_SceneBlurred : register(t1);
SamplerState g_LinearClamp : register(s0);

cbuffer GlassElementCB : register(b0)
{
    float4 g_RectDip;
    float4 g_ViewportDip;
    float4 g_ViewportPx;

    // x = cornerRadiusDip, y = edgeWidthDip, z = ior, w = maxRefractionOffsetDip
    float4 g_OpticalA;
    // x = centralCurvatureDip, y = roughness (blur mix), z = rimWidthDip, w = dispersionPx
    float4 g_OpticalB;
    // x = reflectionStrength, y = enableRefraction (0/1), z = enableBlur (0/1), w = debugViewMode (0=Glass, 1=Normals, 2=Displacement)
    float4 g_OpticalC;

    float4 g_TintColor;
    float4 g_AmbientLight;
    float4 g_CursorState;
    float4 g_MotionState;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID)
{
    // Expand quad to match live elastic stretch/squash (g_MotionState.xy) plus AA padding
    // so the stretched capsule edges are never clipped during rapid spring transitions!
    float2 deform = max(float2(1.0, 1.0), float2(g_MotionState.x, g_MotionState.y));
    float2 expandedSize = g_RectDip.zw * deform;
    float2 center = g_RectDip.xy + g_RectDip.zw * 0.5;
    float2 pad = float2(3.0, 3.0);
    float2 corner = float2((vid & 1) ? 1.0 : 0.0, (vid & 2) ? 1.0 : 0.0);
    float2 dipPos = (center - expandedSize * 0.5 - pad) + corner * (expandedSize + pad * 2.0);
    float2 uv = dipPos * g_ViewportDip.zw;

    VSOut o;
    o.UV = uv;
    o.Pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return o;
}

float4 PSMain(VSOut input) : SV_TARGET
{
    float opacity = g_MotionState.z;
    if (opacity <= 0.001)
        discard;

    float2 dipPos = input.UV * g_ViewportDip.xy;
    float2 rectCenter = g_RectDip.xy + g_RectDip.zw * 0.5;
    float2 halfSize = max(float2(2.0, 2.0), g_RectDip.zw * 0.5);

    float2 deform = max(float2(0.8, 0.8), float2(g_MotionState.x, g_MotionState.y));
    float2 localDip = (dipPos - rectCenter) / deform;

    float radius = min(g_OpticalA.x, min(halfSize.x, halfSize.y));
    float signedDist = sdRoundedBox(localDip, halfSize, radius);

    float pxToDip = g_ViewportDip.x * g_ViewportPx.z;
    float aaWidth = max(0.65 * pxToDip, 0.5);
    float coverage = 1.0 - smoothstep(-aaWidth, aaWidth, signedDist);
    if (coverage <= 0.001)
        discard;

    float edgeWidth = min(g_OpticalA.y, min(halfSize.x, halfSize.y) * 0.85);
    float centralCurv = g_OpticalB.x;

    // 1. Compute 3D SDF surface normal (flat in interior when centralCurv == 0, curved strictly at edge!)
    float3 normal = ComputeGlassNormal(localDip, halfSize, radius, edgeWidth, centralCurv);

    // 2. Compute physical Snell's law UV displacement (concentrated cleanly near the glass edge)
    float ior = g_OpticalA.z;
    float maxOffsetDip = g_OpticalA.w;
    float pressFactor = 1.0 + g_CursorState.w * 0.14;
    float localThickness = GlassHeightProfile(signedDist, halfSize, edgeWidth, centralCurv) * 1.55 * pressFactor;

    float2 refractOffsetUV = ComputeRefractionOffsetUV(
        normal,
        ior,
        localThickness,
        maxOffsetDip,
        g_ViewportDip.zw);

    int debugMode = (int)round(g_OpticalC.w);
    if (debugMode == 1)
    {
        float3 nVis = normal * 0.5 + 0.5;
        float a = coverage * opacity;
        return float4(nVis * a, a);
    }
    if (debugMode == 2)
    {
        float2 dipShift = refractOffsetUV * g_ViewportDip.xy;
        float mag = saturate(length(dipShift) / max(0.5, maxOffsetDip));
        float3 heat = float3(
            saturate(dipShift.x / max(0.5, maxOffsetDip) * 0.5 + 0.5),
            saturate(dipShift.y / max(0.5, maxOffsetDip) * 0.5 + 0.5),
            mag);
        float a = coverage * opacity;
        return float4(heat * a, a);
    }

    // 3. Sample refracted scene (sharp + soft frosted blur + optional micro edge dispersion)
    float edgeCurvFactor = saturate(length(normal.xy) * 1.4);
    float4 refracted = SampleRefractedScene(
        g_SceneSharp,
        g_SceneBlurred,
        g_LinearClamp,
        input.UV,
        refractOffsetUV,
        edgeCurvFactor,
        g_OpticalB.y,
        g_OpticalB.w,
        g_ViewportPx.zw,
        g_OpticalC.y,
        g_OpticalC.z);

    float bgAlpha = max(refracted.a, 0.001);
    float3 transmitted = refracted.rgb / bgAlpha;

    // 4. Perfectly flat, uniform glass body tint (ZERO vertical 3D shading, ZERO top white band, ZERO bottom shadow!)
    float tintAlpha = saturate(g_TintColor.a);
    float3 color = lerp(transmitted, g_TintColor.rgb, tintAlpha);

    // 5. Razor-thin iOS 26/27 dual-diagonal luminous rim strictly around the outer perimeter
    float2 localNorm = clamp(localDip / halfSize, -1.0, 1.0);
    GlassLightResult light = ComputeGlassLighting(
        normal,
        signedDist,
        localNorm,
        g_CursorState.xy,
        g_CursorState.z,
        g_OpticalB.z,
        g_OpticalC.x,
        g_AmbientLight.w,
        g_TintColor.rgb,
        tintAlpha,
        g_AmbientLight.rgb);

    color += light.Rim;

    // Subtle press brightness lift (flat tactile feedback without 3D bulge)
    color = saturate(color + float3(0.03, 0.035, 0.04) * g_CursorState.w * g_OpticalC.x);

    // 6. Static deterministic anti-banding grain
    float grain = StaticInterleavedGrain(input.Pos.xy) * g_MotionState.w;
    color = saturate(color + grain);

    float rimAlpha = saturate(max(light.Rim.r, max(light.Rim.g, light.Rim.b)));
    float outAlpha = saturate(max(refracted.a, tintAlpha + rimAlpha * 0.70)) * coverage * opacity;
    return float4(color * outAlpha, outAlpha);
}

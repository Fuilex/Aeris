// Aeris Liquid Glass — Master SM5.0 Optical Glass Shader
// Renders each Liquid Glass lens over the GPU scene texture using SDF geometry,
// Snell's Law refraction, Fresnel-Schlick reflectance, specular highlights, and anti-banding grain.

#include "RoundedRectangleSDF.hlsl"
#include "GlassRefraction.hlsl"
#include "GlassLighting.hlsl"

Texture2D g_SceneSharp   : register(t0);
Texture2D g_SceneBlurred : register(t1);
SamplerState g_LinearClamp : register(s0);

cbuffer GlassElementCB : register(b0)
{
    // Element rectangle in DIP (x, y, width, height)
    float4 g_RectDip;
    // Viewport size in DIP (w, h) and inverse viewport in DIP (1/w, 1/h)
    float4 g_ViewportDip;
    // Viewport size in physical pixels (w, h) and inverse (1/w, 1/h)
    float4 g_ViewportPx;

    // Geometry & refraction parameters:
    // x = cornerRadiusDip, y = edgeWidthDip, z = ior, w = maxRefractionOffsetDip
    float4 g_OpticalA;
    // x = centralCurvatureDip, y = roughness (blur mix), z = rimWidthDip, w = dispersionPx
    float4 g_OpticalB;
    // x = reflectionStrength, y = enableRefraction (0/1), z = enableBlur (0/1), w = debugViewMode (0=Glass, 1=Normals, 2=Displacement)
    float4 g_OpticalC;

    // Tint color (linear RGB) and tint opacity (w)
    float4 g_TintColor;
    // Mode/ambient reactive lighting color (RGB) and isDarkTheme (w)
    float4 g_AmbientLight;
    // Cursor state: xy = damped cursor in local norm [-1,1], z = cursorProximity [0,1], w = pressDepth [0,1]
    float4 g_CursorState;
    // Elastic deformation: x = stretchX, y = squashY, z = opacity, w = grainStrength
    float4 g_MotionState;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

// Fullscreen-quad / element-quad vertex shader (4 vertices via TriangleStrip, no vertex buffer needed!)
VSOut VSMain(uint vid : SV_VertexID)
{
    // Expand quad by 2 DIP around element rect for clean analytical anti-aliasing on outer rim
    float pad = 2.0;
    float2 corner = float2((vid & 1) ? 1.0 : 0.0, (vid & 2) ? 1.0 : 0.0);
    float2 dipPos = (g_RectDip.xy - pad) + corner * (g_RectDip.zw + pad * 2.0);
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

    // Apply subtle live elastic stretch/squash deformation directly in SDF space
    // so optical normals & refraction recompute for the deformed capsule geometry!
    float2 deform = max(float2(0.8, 0.8), float2(g_MotionState.x, g_MotionState.y));
    float2 localDip = (dipPos - rectCenter) / deform;

    float radius = min(g_OpticalA.x, min(halfSize.x, halfSize.y));
    float signedDist = sdRoundedBox(localDip, halfSize, radius);

    // Analytic pixel-accurate anti-aliasing (adapts to 100%, 125%, 150%, 200% DPI scaling!)
    float pxToDip = g_ViewportDip.x * g_ViewportPx.z;
    float aaWidth = max(0.65 * pxToDip, 0.5);
    float coverage = 1.0 - smoothstep(-aaWidth, aaWidth, signedDist);
    if (coverage <= 0.001)
        discard;

    float edgeWidth = min(g_OpticalA.y, min(halfSize.x, halfSize.y) * 0.92);
    float centralCurv = g_OpticalB.x;

    // 1. Compute physical 3D surface normal from SDF thickness profile
    float3 normal = ComputeGlassNormal(localDip, halfSize, radius, edgeWidth, centralCurv);

    // 2. Compute physical Snell's law UV displacement
    float ior = g_OpticalA.z;
    float maxOffsetDip = g_OpticalA.w;
    float pressFactor = 1.0 + g_CursorState.w * 0.14;
    float localThickness = GlassHeightProfile(signedDist, halfSize, edgeWidth, centralCurv) * 1.65 * pressFactor;

    float2 refractOffsetUV = ComputeRefractionOffsetUV(
        normal,
        ior,
        localThickness,
        maxOffsetDip,
        g_ViewportDip.zw);

    int debugMode = (int)round(g_OpticalC.w);

    // Debug View 1: Surface Normals visualization (X=R, Y=G, Z=B)
    if (debugMode == 1)
    {
        float3 nVis = normal * 0.5 + 0.5;
        float a = coverage * opacity;
        return float4(nVis * a, a);
    }

    // Debug View 2: UV Displacement magnitude & direction visualization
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

    // 3. Sample refracted scene (sharp + optional blurred roughness + micro edge dispersion)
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

    // Un-premultiply scene sample safely for linear optical blending
    float bgAlpha = max(refracted.a, 0.001);
    float3 transmitted = refracted.rgb / bgAlpha;

    // 4. Compute glass tint & subtle Apple iOS 26 vertical depth luminance
    float2 localNorm = clamp(localDip / halfSize, -1.0, 1.0);
    float tintAlpha = saturate(g_TintColor.a);
    float verticalShade = lerp(1.06, 0.92, saturate(localNorm.y * 0.5 + 0.5));
    float3 shadedTint = saturate(g_TintColor.rgb * verticalShade);
    float3 glassBody = lerp(transmitted, shadedTint, tintAlpha);

    // 5. Compute Fresnel, edge specular, iOS 26 dual-diagonal hairline rim, and subtle inner bounce
    GlassLightResult light = ComputeGlassLighting(
        normal,
        signedDist,
        localNorm,
        g_CursorState.xy,
        g_CursorState.z,
        ior,
        g_OpticalB.z,
        g_OpticalC.x,
        g_AmbientLight.w,
        g_AmbientLight.rgb);

    // Whisper-subtle Fresnel lift strictly near grazing edges (no milky border!)
    float3 fresnelTint = lerp(float3(1.0, 1.0, 1.0), g_AmbientLight.rgb, 0.25);
    float fresnelWeight = saturate(light.Fresnel * 0.35 * g_OpticalC.x);
    float3 color = lerp(glassBody, fresnelTint, fresnelWeight * 0.14);

    // Add specular, hairline rim, and whisper inner reflection
    color += light.Specular + light.Rim + light.InnerBounce;

    // Gentle press tightening/brightening (iOS 26 interactive glass feedback)
    color = saturate(color + float3(0.035, 0.04, 0.045) * g_CursorState.w * g_OpticalC.x);

    // 6. Static deterministic grain to prevent 8-bit gradient banding
    float grain = StaticInterleavedGrain(input.Pos.xy) * g_MotionState.w;
    color = saturate(color + grain);

    // Preserve window backdrop transparency (Level A Acrylic) while keeping glass tint & rim crisp
    float outAlpha = saturate(max(refracted.a, tintAlpha + length(light.Rim) * 0.55)) * coverage * opacity;
    return float4(color * outAlpha, outAlpha);
}

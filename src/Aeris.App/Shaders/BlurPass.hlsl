// Aeris Liquid Glass — Separable 9-Tap GPU Gaussian Blur Pass
// Runs on a reused half-resolution render target ONLY when blur is enabled.

Texture2D g_Source : register(t0);
SamplerState g_LinearClamp : register(s0);

cbuffer BlurCB : register(b0)
{
    // xy = blur step in UV space (horizontal or vertical), z = radiusScale, w = unused
    float4 g_DirectionAndScale;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID)
{
    float2 uv = float2((vid & 1) ? 1.0 : 0.0, (vid & 2) ? 1.0 : 0.0);
    VSOut o;
    o.UV = uv;
    o.Pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return o;
}

float4 PSMain(VSOut input) : SV_TARGET
{
    static const float weights[5] = { 0.22702703, 0.19459459, 0.12162162, 0.05405405, 0.01621622 };
    float2 stepUV = g_DirectionAndScale.xy * g_DirectionAndScale.z;

    float4 sum = g_Source.Sample(g_LinearClamp, input.UV) * weights[0];
    [unroll]
    for (int i = 1; i < 5; i++)
    {
        float2 off = stepUV * (float)i;
        sum += g_Source.Sample(g_LinearClamp, saturate(input.UV + off)) * weights[i];
        sum += g_Source.Sample(g_LinearClamp, saturate(input.UV - off)) * weights[i];
    }
    return sum;
}

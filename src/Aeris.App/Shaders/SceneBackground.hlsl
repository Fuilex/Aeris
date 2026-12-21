// Aeris Liquid Glass — Unified GPU Scene & ListeningModeVisualizer Shader (SM5.0)
// Renders the real internal Aeris scene into SceneRT so every Liquid Glass surface
// physically refracts the theme backdrop, ambient aura orbs, acoustic listening-mode waves,
// underlying track/toggle surfaces, and (in --glass-debug) high-contrast test patterns + text.

Texture2D g_OverlayTex : register(t0); // Optional crisp static overlay (debug text in --glass-debug)
SamplerState g_LinearClamp : register(s0);

cbuffer SceneCB : register(b0)
{
    // x = widthDip, y = heightDip, z = timeSec, w = sceneMode (0 = Aeris Main, 1 = Glass Debug)
    float4 g_ViewportTime;
    // Base vertical gradient colors (sRGB-ready premultiplied output at end)
    float4 g_BaseTop;       // rgb = top color, a = top alpha (1.0 opaque, <1.0 with DWM Acrylic)
    float4 g_BaseMid;       // rgb = mid color, a = mid alpha
    float4 g_BaseBot;       // rgb = bot color, a = bot alpha

    // Ambient Aura Orbs (3 orbs: xy = centerDip, z = radiusDip, w = intensity)
    float4 g_Orb1Geom;
    float4 g_Orb1Color;     // rgb = color, w = showOrbs (0/1)
    float4 g_Orb2Geom;
    float4 g_Orb2Color;
    float4 g_Orb3Geom;
    float4 g_Orb3Color;

    // ListeningModeVisualizer state:
    // x = activeMode (0=Off, 1=NoiseCancellation, 2=Transparency, 3=Adaptive)
    // y = animElapsedSec (since mode confirmation)
    // z = animIntensity [0..1]
    // w = ambientCalmTintWeight [0..1]
    float4 g_ModeState;

    // Normalized acoustic emitter positions (in DIP):
    // xy = left bud/cup emitter, zw = right bud/cup emitter
    float4 g_EmitterPos;

    // Ambient mode color atmosphere (interpolated smoothly in linear space on CPU):
    // rgb = linear tint, w = isDarkTheme (0/1)
    float4 g_ModeAtmosphere;

    // Underlying UI color-refraction patches (e.g. ModeBar track subtle backdrop, Volume fill, active toggles)
    // Up to 4 colored backing pills rendered into SceneRT so glass lenses/thumbs refract real underlying color!
    float4 g_PatchRect0;    // xy = posDip, zw = sizeDip
    float4 g_PatchColor0;   // rgb = color, a = cornerRadiusDip (negative if inactive)
    float4 g_PatchRect1;
    float4 g_PatchColor1;
    float4 g_PatchRect2;
    float4 g_PatchColor2;
    float4 g_PatchRect3;
    float4 g_PatchColor3;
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

float sdRoundRect2D(float2 p, float2 b, float r)
{
    float rr = min(r, min(b.x, b.y));
    float2 q = abs(p) - (b - float2(rr, rr));
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - rr;
}

float3 EvalAuraOrb(float2 dipPos, float4 geom, float3 col)
{
    float r = max(1.0, geom.z);
    float d = length(dipPos - geom.xy) / r;
    float falloff = saturate(1.0 - d);
    float smoothFall = falloff * falloff * (3.0 - 2.0 * falloff);
    return col * (smoothFall * geom.w);
}

// 1. NOISE CANCELLATION: Soft external acoustic waves converge inward toward L/R buds and dissipate into calm silence.
float3 EvalNoiseCancellationViz(float2 dipPos, float2 leftPos, float2 rightPos, float t, float intensity, float isDark)
{
    float3 acc = float3(0.0, 0.0, 0.0);
    float3 waveCol = lerp(float3(0.28, 0.48, 0.72), float3(0.54, 0.74, 0.96), isDark);

    // 0..100ms dim, 100..650ms converging waves, 650..900ms settle into cool graphite/blue stillness
    float activeEnv = smoothstep(0.06, 0.16, t) * (1.0 - smoothstep(0.52, 0.88, t));
    if (activeEnv > 0.001)
    {
        [unroll]
        for (int w = 0; w < 3; w++)
        {
            float delay = 0.08 + (float)w * 0.095;
            float progress = saturate((t - delay) / 0.48);
            if (progress <= 0.0 || progress >= 1.0) continue;

            // Ease-out inward motion from outer radius (118 DIP) toward bud (14 DIP)
            float eased = 1.0 - pow(1.0 - progress, 2.3);
            float radius = lerp(118.0, 14.0, eased);

            // Amplitude attenuates as waves approach the AirPods (visual noise absorption)
            float absorbFade = sin(progress * 3.14159265) * (1.0 - progress * 0.58);
            float ringWidth = lerp(2.2, 1.1, progress);

            // Left earbud incoming wave (primarily from outer-left hemisphere)
            float2 dL = dipPos - leftPos;
            float distL = length(dL);
            float dirL = saturate((-dL.x / max(1.0, distL)) * 0.65 + 0.45);
            float waveL = exp(-pow((distL - radius) / ringWidth, 2.0)) * dirL;

            // Right earbud incoming wave (primarily from outer-right hemisphere)
            float2 dR = dipPos - rightPos;
            float distR = length(dR);
            float dirR = saturate((dR.x / max(1.0, distR)) * 0.65 + 0.45);
            float waveR = exp(-pow((distR - radius) / ringWidth, 2.0)) * dirR;

            // Subtle wave opacity: 8-22%
            acc += waveCol * ((waveL + waveR) * absorbFade * 0.19);
        }
    }

    // Calm settled graphite-blue hush halo behind buds (no constant motion after 900 ms)
    float settle = smoothstep(0.45, 0.90, t);
    float2 midPos = (leftPos + rightPos) * 0.5;
    float hushField = exp(-dot(dipPos - midPos, dipPos - midPos) / (115.0 * 115.0));
    acc += float3(0.08, 0.17, 0.30) * (hushField * settle * 0.16 * isDark);

    return acc * intensity;
}

// 2. TRANSPARENCY: Soft light blooms behind AirPods; airy arcs expand outward into the interface (refracting through glass!).
float3 EvalTransparencyViz(float2 dipPos, float2 leftPos, float2 rightPos, float t, float intensity, float isDark)
{
    float3 acc = float3(0.0, 0.0, 0.0);
    float3 airCol = lerp(float3(0.32, 0.60, 0.88), float3(0.84, 0.92, 1.0), isDark);
    float3 bloomCol = lerp(float3(0.55, 0.78, 0.98), float3(0.76, 0.88, 1.0), isDark);

    float2 midPos = (leftPos + rightPos) * 0.5;

    // 0..120ms soft central bloom behind AirPods -> settles into light airy clarity
    float bloomIn = smoothstep(0.0, 0.16, t);
    float bloomPulse = bloomIn * lerp(1.0, 0.42, smoothstep(0.35, 1.05, t));
    float dMid = length(dipPos - midPos);
    acc += bloomCol * (exp(-(dMid * dMid) / (135.0 * 135.0)) * bloomPulse * (isDark > 0.5 ? 0.16 : 0.12));

    // 120..850ms outward-expanding airy arcs from L & R emitters (slight speed & delay stagger)
    [unroll]
    for (int w = 0; w < 3; w++)
    {
        float delayL = 0.08 + (float)w * 0.11;
        float delayR = delayL + 0.035; // subtle organic L/R stagger

        float pL = saturate((t - delayL) / 0.76);
        float pR = saturate((t - delayR) / 0.78);

        if (pL > 0.0 && pL < 1.0)
        {
            float eL = 1.0 - pow(1.0 - pL, 2.1);
            float radL = lerp(16.0, 290.0, eL); // reaches down behind ListeningModeBar so glass refracts the wave!
            float thickL = lerp(2.0, 14.0, eL);
            float fadeL = smoothstep(0.0, 0.15, pL) * pow(1.0 - pL, 1.65);
            float distL = length(dipPos - leftPos);
            float arcL = exp(-pow((distL - radL) / thickL, 2.0));
            acc += airCol * (arcL * fadeL * (isDark > 0.5 ? 0.21 : 0.14));
        }

        if (pR > 0.0 && pR < 1.0)
        {
            float eR = 1.0 - pow(1.0 - pR, 2.0);
            float radR = lerp(16.0, 280.0, eR);
            float thickR = lerp(2.0, 14.0, eR);
            float fadeR = smoothstep(0.0, 0.15, pR) * pow(1.0 - pR, 1.65);
            float distR = length(dipPos - rightPos);
            float arcR = exp(-pow((distR - radR) / thickR, 2.0));
            acc += airCol * (arcR * fadeR * (isDark > 0.5 ? 0.20 : 0.13));
        }
    }

    return acc * intensity;
}

// 3. ADAPTIVE AUDIO: Two opposing luminous procedural silk flows curve around L/R AirPods and merge in the center.
// Palette: Ice Blue, Muted Teal, Silver, subtle Pearl — zero saturated purple, zero RGB rainbow!
float3 EvalAdaptiveViz(float2 dipPos, float2 leftPos, float2 rightPos, float t, float intensity, float isDark)
{
    float3 iceBlue  = float3(0.42, 0.78, 0.98);
    float3 softTeal = float3(0.36, 0.80, 0.78);
    float3 pearl    = float3(0.86, 0.93, 0.97);

    float2 midPos = (leftPos + rightPos) * 0.5;
    float2 rel = dipPos - midPos;

    // 1000..1400ms smooth entrance -> settles to a very gentle ambient pearlescent sheen (zero heavy idle loop)
    float intro = smoothstep(0.0, 0.25, t);
    float flowEnv = intro * (1.0 - smoothstep(0.88, 1.38, t));
    float settleEnv = smoothstep(0.65, 1.30, t);

    float3 acc = float3(0.0, 0.0, 0.0);

    if (flowEnv > 0.001)
    {
        float p1 = saturate(t / 1.15);
        float p2 = saturate((t - 0.06) / 1.22);

        // Flow 1: Left -> Right curved silk ribbon sweeping smoothly around AirPods
        float xNorm = rel.x / 185.0; // roughly [-1.2, 1.2]
        float head1 = lerp(-1.25, 1.35, 1.0 - pow(1.0 - p1, 1.8));
        float curve1Y = sin(xNorm * 2.4 - p1 * 3.2) * 26.0 + cos(xNorm * 1.3) * 10.0;
        float dist1Y = abs(rel.y - curve1Y);
        float tail1 = smoothstep(head1 - 1.35, head1 - 0.15, xNorm) * (1.0 - smoothstep(head1 - 0.10, head1 + 0.35, xNorm));
        float ribbon1 = exp(-pow(dist1Y / 24.0, 2.0)) * tail1;

        // Flow 2: Right -> Left opposing flow with distinct speed & curvature
        float head2 = lerp(1.25, -1.35, 1.0 - pow(1.0 - p2, 1.7));
        float curve2Y = -sin(xNorm * 2.1 + p2 * 2.8) * 22.0 + sin(xNorm * 1.6) * 12.0;
        float dist2Y = abs(rel.y - curve2Y);
        float tail2 = smoothstep(head2 + 1.35, head2 + 0.15, xNorm) * (1.0 - smoothstep(head2 + 0.10, head2 - 0.35, xNorm));
        float ribbon2 = exp(-pow(dist2Y / 22.0, 2.0)) * tail2;

        // Central harmonious merge glow where opposing streams meet
        float mergeField = exp(-dot(rel, rel) / (92.0 * 92.0)) * sin(p1 * 3.14159265);
        float overlap = saturate(ribbon1 * ribbon2 * 3.5);

        float3 flowColor = iceBlue * (ribbon1 * 0.24)
                         + softTeal * (ribbon2 * 0.22)
                         + pearl * ((overlap * 0.22) + (mergeField * 0.14));

        // Soft vertical containment around hero + upper mode bar
        float vMask = exp(-pow(rel.y / 130.0, 2.0));
        acc += flowColor * (flowEnv * vMask * (isDark > 0.5 ? 1.0 : 0.72));
    }

    // Calm settled pearlescent balance halo after 1.35s
    float softAmbient = exp(-dot(rel, rel) / (155.0 * 155.0));
    float3 calmTint = lerp(iceBlue, softTeal, saturate(rel.x / 220.0 + 0.5));
    calmTint = lerp(calmTint, pearl, 0.35);
    acc += calmTint * (softAmbient * settleEnv * (isDark > 0.5 ? 0.14 : 0.09));

    return acc * intensity;
}

float4 RenderDebugScene(float2 dipPos, float2 uv)
{
    float isDark = g_ModeAtmosphere.w;
    float t = g_ViewportTime.z;

    // Base dark/light studio backdrop
    float3 baseBg = isDark > 0.5 ? float3(0.08, 0.09, 0.12) : float3(0.92, 0.94, 0.97);

    // Moving high-contrast geometric grid (makes optical refraction bending unmistakably obvious!)
    float2 scrollPos = dipPos + float2(t * 28.0, sin(t * 0.7) * 14.0);
    float gridSpacing = 28.0;
    float2 gridCell = abs(frac(scrollPos / gridSpacing + 0.5) - 0.5) * gridSpacing;
    float lineMask = 1.0 - smoothstep(0.65, 1.45, min(gridCell.x, gridCell.y));

    float3 gridCol = isDark > 0.5 ? float3(0.32, 0.36, 0.44) : float3(0.62, 0.67, 0.74);
    float3 col = lerp(baseBg, gridCol, lineMask * 0.85);

    // Crisp colored vertical test stripes behind the central area (proves optical bending on straight lines!)
    float stripeX = dipPos.x - g_ViewportTime.x * 0.5 + sin(t * 0.9) * 36.0;
    float3 stripePalette[5] = {
        float3(0.04, 0.52, 1.00), // Apple Blue
        float3(0.19, 0.82, 0.35), // Apple Green
        float3(1.00, 0.62, 0.04), // Apple Amber
        float3(1.00, 0.22, 0.37), // Apple Rose
        float3(0.22, 0.74, 0.97)  // Apple Sky
    };

    [unroll]
    for (int i = 0; i < 5; i++)
    {
        float cx = ((float)i - 2.0) * 56.0;
        float barMask = 1.0 - smoothstep(4.0, 5.2, abs(stripeX - cx));
        col = lerp(col, stripePalette[i], barMask * 0.92);
    }

    // Crisp diagonal reference line
    float diag = abs((dipPos.y - g_ViewportTime.y * 0.5) - (dipPos.x - g_ViewportTime.x * 0.5) * 0.35);
    float diagMask = 1.0 - smoothstep(1.2, 2.2, diag);
    col = lerp(col, isDark > 0.5 ? float3(0.95, 0.96, 1.0) : float3(0.10, 0.12, 0.16), diagMask * 0.85);

    // Composite crisp text overlay texture (premultiplied) so text ALSO bends optically through the glass lens!
    float4 overlay = g_OverlayTex.Sample(g_LinearClamp, uv);
    col = col * (1.0 - overlay.a) + overlay.rgb;

    return float4(saturate(col), 1.0);
}

void ApplyBackingPatchPremul(float2 dipPos, float4 rect, float4 colorAndRadius, inout float3 premulRgb, inout float alpha)
{
    if (colorAndRadius.a < 0.0 || rect.z <= 0.5 || rect.w <= 0.5)
        return;

    float2 center = rect.xy + rect.zw * 0.5;
    float2 halfSz = rect.zw * 0.5;
    float d = sdRoundRect2D(dipPos - center, halfSz, colorAndRadius.a);
    float mask = 1.0 - smoothstep(-0.6, 0.6, d);
    if (mask > 0.001)
    {
        float patchA = mask * 0.88;
        premulRgb = colorAndRadius.rgb * patchA + premulRgb * (1.0 - patchA);
        alpha = patchA + alpha * (1.0 - patchA);
    }
}

float4 PSMain(VSOut input) : SV_TARGET
{
    float2 dipPos = input.UV * g_ViewportTime.xy;

    if (g_ViewportTime.w > 0.5)
    {
        return RenderDebugScene(dipPos, input.UV);
    }

    // 1. Base vertical theme gradient (with alpha supporting Level A Windows 11 DWM Acrylic!)
    float y = input.UV.y;
    float4 baseCol = (y < 0.48)
        ? lerp(g_BaseTop, g_BaseMid, y / 0.48)
        : lerp(g_BaseMid, g_BaseBot, (y - 0.48) / 0.52);

    float3 premulRgb = baseCol.rgb * baseCol.a;
    float alpha = baseCol.a;
    float isDark = g_ModeAtmosphere.w;

    // 2. Luminous light contributions (Aura Orbs + ListeningModeVisualizer waves + mode atmosphere)
    // Kept separate from baseCol.a so Clear Liquid Glass (baseCol.a ~ 0.06) never suppresses wave animations!
    float3 lightRgb = float3(0.0, 0.0, 0.0);

    if (g_Orb1Color.w > 0.5)
    {
        float orbVisibility = lerp(0.55, 1.0, saturate(baseCol.a * 1.4));
        lightRgb += EvalAuraOrb(dipPos, g_Orb1Geom, g_Orb1Color.rgb) * orbVisibility;
        lightRgb += EvalAuraOrb(dipPos, g_Orb2Geom, g_Orb2Color.rgb) * orbVisibility;
        lightRgb += EvalAuraOrb(dipPos, g_Orb3Geom, g_Orb3Color.rgb) * orbVisibility;
    }

    // 3. ListeningModeVisualizer acoustic waves & mode atmosphere
    int mode = (int)round(g_ModeState.x);
    float animT = g_ModeState.y;
    float animInt = g_ModeState.z;

    // Boost wave luminance slightly on Clear Liquid Glass so waves read crisply over arbitrary desktop wallpapers
    float clearGlassBoost = lerp(1.38, 1.0, saturate(baseCol.a * 1.6));

    if (animInt > 0.001)
    {
        if (mode == 1)
        {
            // Noise Cancellation: slight ambient dimming during initial 0-100ms hush
            float dimEnv = smoothstep(0.0, 0.12, animT) * (1.0 - smoothstep(0.55, 0.90, animT));
            premulRgb *= (1.0 - dimEnv * 0.10 * animInt);
            lightRgb += EvalNoiseCancellationViz(dipPos, g_EmitterPos.xy, g_EmitterPos.zw, animT, animInt, isDark) * clearGlassBoost;
        }
        else if (mode == 2)
        {
            lightRgb += EvalTransparencyViz(dipPos, g_EmitterPos.xy, g_EmitterPos.zw, animT, animInt, isDark) * clearGlassBoost;
        }
        else if (mode == 3)
        {
            lightRgb += EvalAdaptiveViz(dipPos, g_EmitterPos.xy, g_EmitterPos.zw, animT, animInt, isDark) * clearGlassBoost;
        }
    }

    // Continuous smooth linear mode-ambient tint (zero hard jumps!)
    float2 heroMid = (g_EmitterPos.xy + g_EmitterPos.zw) * 0.5;
    float modeGlow = exp(-dot(dipPos - heroMid, dipPos - heroMid) / (230.0 * 230.0));
    lightRgb += g_ModeAtmosphere.rgb * (modeGlow * g_ModeState.w * clearGlassBoost);

    // Composite luminous light in valid premultiplied BGRA (keeps clear glass transparent where light == 0,
    // while giving full crisp visibility to listening-mode waves over Clear Liquid Glass!)
    lightRgb = saturate(lightRgb);
    float lightPeak = max(lightRgb.r, max(lightRgb.g, lightRgb.b));
    premulRgb = saturate(premulRgb + lightRgb);
    alpha = saturate(max(alpha, lightPeak));

    // 4. Underlying interactive color surfaces (toggle tracks, volume bar backing) for glass thumb refraction
    ApplyBackingPatchPremul(dipPos, g_PatchRect0, g_PatchColor0, premulRgb, alpha);
    ApplyBackingPatchPremul(dipPos, g_PatchRect1, g_PatchColor1, premulRgb, alpha);
    ApplyBackingPatchPremul(dipPos, g_PatchRect2, g_PatchColor2, premulRgb, alpha);
    ApplyBackingPatchPremul(dipPos, g_PatchRect3, g_PatchColor3, premulRgb, alpha);

    // Premultiplied BGRA output for WPF D3DImage compositing
    return float4(saturate(premulRgb), saturate(alpha));
}

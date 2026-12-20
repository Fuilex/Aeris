using System.Numerics;
using System.Runtime.InteropServices;

namespace Aeris.App.Rendering;

/// <summary>
/// Live geometric & optical state of one Liquid Glass UI lens rendered on the GPU.
/// Updated directly in-place on a reused list with zero per-frame allocations.
/// </summary>
public struct GlassElementDescriptor
{
    public float X;
    public float Y;
    public float Width;
    public float Height;
    public float CornerRadius;
    public float StretchX;
    public float SquashY;
    public float Opacity;
    public float PressDepth;
    public Vector3 TintRgb;
    public GlassMaterialParameters Material;
}

/// <summary>
/// Backing color patch rendered into SceneRT beneath glass thumbs/bars so switches and
/// sliders physically refract their underlying color!
/// </summary>
public struct SceneBackingPatch
{
    public float X;
    public float Y;
    public float Width;
    public float Height;
    public Vector3 ColorRgb;
    public float CornerRadius; // < 0 means inactive
}

/// <summary>
/// Per-frame GPU scene state uploaded once to SceneCB.
/// </summary>
public struct SceneRenderParameters
{
    public float WidthDip;
    public float HeightDip;
    public float TimeSec;
    public bool IsDebugScene;
    public bool IsDarkTheme;

    public Vector4 BaseTop;
    public Vector4 BaseMid;
    public Vector4 BaseBot;

    public bool ShowAuraOrbs;
    public Vector4 Orb1Geom;
    public Vector3 Orb1Color;
    public Vector4 Orb2Geom;
    public Vector3 Orb2Color;
    public Vector4 Orb3Geom;
    public Vector3 Orb3Color;

    public int ListeningModeIndex; // 0=Off, 1=ANC, 2=Transparency, 3=Adaptive
    public float ModeAnimElapsedSec;
    public float ModeAnimIntensity;
    public float ModeAmbientWeight;
    public Vector2 LeftEmitterDip;
    public Vector2 RightEmitterDip;
    public Vector3 ModeAtmosphereRgb;

    public SceneBackingPatch Patch0;
    public SceneBackingPatch Patch1;
    public SceneBackingPatch Patch2;
    public SceneBackingPatch Patch3;
}

// --- 16-byte aligned HLSL Constant Buffers (exact layout match with .hlsl files!) ---

[StructLayout(LayoutKind.Sequential)]
internal struct GlassElementCB
{
    public Vector4 RectDip;
    public Vector4 ViewportDip;
    public Vector4 ViewportPx;
    public Vector4 OpticalA;     // radius, edgeWidth, ior, maxRefraction
    public Vector4 OpticalB;     // centralCurvature, roughness, rimWidth, dispersionPx
    public Vector4 OpticalC;     // reflectionStrength, enableRefraction, enableBlur, debugViewMode
    public Vector4 TintColor;    // rgb, tintOpacity
    public Vector4 AmbientLight; // rgb, isDarkTheme
    public Vector4 CursorState;  // localNorm.xy, cursorProximity, pressDepth
    public Vector4 MotionState;  // stretchX, squashY, opacity, grainStrength
}

[StructLayout(LayoutKind.Sequential)]
internal struct BlurCB
{
    public Vector4 DirectionAndScale;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SceneCB
{
    public Vector4 ViewportTime;
    public Vector4 BaseTop;
    public Vector4 BaseMid;
    public Vector4 BaseBot;
    public Vector4 Orb1Geom;
    public Vector4 Orb1Color;
    public Vector4 Orb2Geom;
    public Vector4 Orb2Color;
    public Vector4 Orb3Geom;
    public Vector4 Orb3Color;
    public Vector4 ModeState;
    public Vector4 EmitterPos;
    public Vector4 ModeAtmosphere;
    public Vector4 PatchRect0;
    public Vector4 PatchColor0;
    public Vector4 PatchRect1;
    public Vector4 PatchColor1;
    public Vector4 PatchRect2;
    public Vector4 PatchColor2;
    public Vector4 PatchRect3;
    public Vector4 PatchColor3;
}

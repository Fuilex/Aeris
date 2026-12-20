// Aeris Liquid Glass — Signed Distance Field & Convex Lens Thickness Profile
// Computes exact rounded-rectangle / capsule / circle SDF, continuous C1 glass height h(d),
// and normalized 3D surface normals for physical Snell's law refraction & specular lighting.

#ifndef AERIS_ROUNDED_RECTANGLE_SDF_HLSL
#define AERIS_ROUNDED_RECTANGLE_SDF_HLSL

// Signed distance to a rounded rectangle centered at origin with half-extents b and corner radius r.
// Negative inside, 0 on boundary, positive outside.
float sdRoundedBox(float2 p, float2 b, float r)
{
    float rr = min(r, min(b.x, b.y));
    float2 q = abs(p) - (b - float2(rr, rr));
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - rr;
}

// Smooth convex glass thickness profile in DIP units.
// - Near the boundary (0 .. edgeWidth): steep circular-arc lens bevel (high slope -> strong optical bend).
// - Across the interior: subtle dome curvature controlled by centralCurvature (0 .. 1.5 DIP).
float GlassHeightProfile(float signedDist, float2 halfSize, float edgeWidth, float centralCurvature)
{
    float inset = max(0.0, -signedDist);
    float ew = max(1.0, edgeWidth);

    // Normalized bevel parameter u in [0, 1] across the curved rim
    float u = saturate(inset / ew);

    // Quarter-ellipse convex rim profile: smooth derivative, steep near u=0, flat at u=1
    // sqrt(1 - (1-u)^2) with slight softening to avoid infinite gradient at exact border pixel
    float oneMinusU = 1.0 - u;
    float bevelHeight = sqrt(max(0.0, 1.0 - oneMinusU * oneMinusU * 0.96)) * ew;

    // Gentle dome across center so large capsules feel like real curved glass rather than flat plastic
    float minHalf = max(1.0, min(halfSize.x, halfSize.y));
    float domeNorm = saturate(inset / minHalf);
    float domeHeight = (1.0 - (1.0 - domeNorm) * (1.0 - domeNorm)) * centralCurvature;

    return bevelHeight + domeHeight;
}

// Computes exact 3D unit surface normal from the SDF height field using symmetric central differences
// in DIP space, preserving smooth normals across rounded corners and dynamic aspect ratios.
float3 ComputeGlassNormal(float2 localDip, float2 halfSize, float radius, float edgeWidth, float centralCurvature)
{
    const float eps = 0.75; // DIP finite-difference step (sub-bevel, alias-free)

    float dL = sdRoundedBox(localDip - float2(eps, 0.0), halfSize, radius);
    float dR = sdRoundedBox(localDip + float2(eps, 0.0), halfSize, radius);
    float dU = sdRoundedBox(localDip - float2(0.0, eps), halfSize, radius);
    float dD = sdRoundedBox(localDip + float2(0.0, eps), halfSize, radius);

    float hL = GlassHeightProfile(dL, halfSize, edgeWidth, centralCurvature);
    float hR = GlassHeightProfile(dR, halfSize, edgeWidth, centralCurvature);
    float hU = GlassHeightProfile(dU, halfSize, edgeWidth, centralCurvature);
    float hD = GlassHeightProfile(dD, halfSize, edgeWidth, centralCurvature);

    float dhdx = (hR - hL) / (2.0 * eps);
    float dhdy = (hD - hU) / (2.0 * eps);

    // Surface is z = h(x, y); outward normal toward viewer (+z) is normalize(-dh/dx, -dh/dy, 1)
    return normalize(float3(-dhdx, -dhdy, 1.0));
}

#endif // AERIS_ROUNDED_RECTANGLE_SDF_HLSL

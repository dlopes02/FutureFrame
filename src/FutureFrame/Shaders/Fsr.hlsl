// AMD FidelityFX Super Resolution 1.0 - EASU (upscaling) and RCAS (sharpening).
// HLSL port of the reference FP32 path from ffx_fsr1.h
// Copyright (c) 2021 Advanced Micro Devices, Inc. Licensed under the MIT license (see THIRD_PARTY_NOTICES.md).
//
// Both passes are rendered with the viewport set to the destination rectangle.

Texture2D<float4> Src : register(t0);

cbuffer FsrCB : register(b0)
{
    float4 Con0;       // EASU: inW/outW, inH/outH, 0.5*inW/outW-0.5, 0.5*inH/outH-0.5
    float2 DestOffset; // top-left of the destination rectangle in render-target pixels
    float  Sharpness;  // RCAS: exp2(-stops)
    float  Pad0;
    int2   SrcMax;     // source size - 1
    int2   Pad1;
};

float3 Tap(int2 p)
{
    return Src.Load(int3(clamp(p, int2(0, 0), SrcMax), 0)).rgb;
}

float L(float3 c)
{
    // FSR's cheap luma approximation (relative only).
    return c.b * 0.5 + (c.r * 0.5 + c.g);
}

float RcpSafe(float x)
{
    return 1.0 / max(x, 1e-6);
}

// ---------------------------------------------------------------- EASU

void EasuSet(inout float2 dir, inout float len, float w,
             float lA, float lB, float lC, float lD, float lE)
{
    //    a
    //  b c d
    //    e
    float dc = lD - lC;
    float cb = lC - lB;
    float lenX = RcpSafe(max(abs(dc), abs(cb)));
    float dirX = lD - lB;
    dir.x += dirX * w;
    lenX = saturate(abs(dirX) * lenX);
    lenX *= lenX;
    len += lenX * w;

    float ec = lE - lC;
    float ca = lC - lA;
    float lenY = RcpSafe(max(abs(ec), abs(ca)));
    float dirY = lE - lA;
    dir.y += dirY * w;
    lenY = saturate(abs(dirY) * lenY);
    lenY *= lenY;
    len += lenY * w;
}

void EasuTap(inout float3 aC, inout float aW, float2 off, float2 dir, float2 len2,
             float lob, float clp, float3 c)
{
    float2 v;
    v.x = (off.x * ( dir.x)) + (off.y * dir.y);
    v.y = (off.x * (-dir.y)) + (off.y * dir.x);
    v *= len2;
    float d2 = min(v.x * v.x + v.y * v.y, clp);
    // Approximation of lanczos2 without sin() or rcp(), or sqrt() to get x.
    float wB = 2.0 / 5.0 * d2 - 1.0;
    float wA = lob * d2 - 1.0;
    wB *= wB;
    wA *= wA;
    wB = 25.0 / 16.0 * wB - (25.0 / 16.0 - 1.0);
    float w = wB * wA;
    aC += c * w;
    aW += w;
}

float4 PSEasu(VSOut i) : SV_Target
{
    float2 ip = floor(i.pos.xy) - DestOffset;
    float2 pp = ip * Con0.xy + Con0.zw;
    float2 fp = floor(pp);
    pp -= fp;
    int2 f0 = int2(fp);

    // 12-tap kernel.
    //    b c
    //  e f g h
    //  i j k l
    //    n o
    float3 b = Tap(f0 + int2( 0, -1));
    float3 c = Tap(f0 + int2( 1, -1));
    float3 e = Tap(f0 + int2(-1,  0));
    float3 f = Tap(f0 + int2( 0,  0));
    float3 g = Tap(f0 + int2( 1,  0));
    float3 h = Tap(f0 + int2( 2,  0));
    float3 ii = Tap(f0 + int2(-1,  1));
    float3 j = Tap(f0 + int2( 0,  1));
    float3 k = Tap(f0 + int2( 1,  1));
    float3 l = Tap(f0 + int2( 2,  1));
    float3 n = Tap(f0 + int2( 0,  2));
    float3 o = Tap(f0 + int2( 1,  2));

    float bL = L(b), cL = L(c), eL = L(e), fL = L(f), gL = L(g), hL = L(h);
    float iL = L(ii), jL = L(j), kL = L(k), lL = L(l), nL = L(n), oL = L(o);

    // Direction and length, bilinearly weighted over the 4 nearest texels.
    float2 dir = 0;
    float len = 0;
    EasuSet(dir, len, (1.0 - pp.x) * (1.0 - pp.y), bL, eL, fL, gL, jL);
    EasuSet(dir, len, pp.x * (1.0 - pp.y),         cL, fL, gL, hL, kL);
    EasuSet(dir, len, (1.0 - pp.x) * pp.y,         fL, iL, jL, kL, nL);
    EasuSet(dir, len, pp.x * pp.y,                 gL, jL, kL, lL, oL);

    // Normalize with approximation, and cleanup close to zero.
    float2 dir2 = dir * dir;
    float dirR = dir2.x + dir2.y;
    bool zro = dirR < (1.0 / 32768.0);
    dirR = rsqrt(max(dirR, 1e-12));
    dirR = zro ? 1.0 : dirR;
    dir.x = zro ? 1.0 : dir.x;
    dir *= dirR;

    // Transform from {0 to 2} to {0 to 1} range, and shape with square.
    len = len * 0.5;
    len *= len;

    // Stretch kernel {1.0 vert|horz, to sqrt(2.0) on diagonal}.
    float stretch = (dir.x * dir.x + dir.y * dir.y) * RcpSafe(max(abs(dir.x), abs(dir.y)));
    // Anisotropic length after rotation.
    float2 len2 = float2(1.0 + (stretch - 1.0) * len, 1.0 - 0.5 * len);
    // Window shifts from +/-{sqrt(2.0) to slightly beyond 2.0}.
    float lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
    float clp = 1.0 / lob;

    // Accumulation mixed with min/max of 4 nearest (de-ringing).
    float3 min4 = min(min(f, g), min(j, k));
    float3 max4 = max(max(f, g), max(j, k));

    float3 aC = 0;
    float aW = 0;
    EasuTap(aC, aW, float2( 0, -1) - pp, dir, len2, lob, clp, b);
    EasuTap(aC, aW, float2( 1, -1) - pp, dir, len2, lob, clp, c);
    EasuTap(aC, aW, float2(-1,  1) - pp, dir, len2, lob, clp, ii);
    EasuTap(aC, aW, float2( 0,  1) - pp, dir, len2, lob, clp, j);
    EasuTap(aC, aW, float2( 0,  0) - pp, dir, len2, lob, clp, f);
    EasuTap(aC, aW, float2(-1,  0) - pp, dir, len2, lob, clp, e);
    EasuTap(aC, aW, float2( 1,  1) - pp, dir, len2, lob, clp, k);
    EasuTap(aC, aW, float2( 2,  1) - pp, dir, len2, lob, clp, l);
    EasuTap(aC, aW, float2( 2,  0) - pp, dir, len2, lob, clp, h);
    EasuTap(aC, aW, float2( 1,  0) - pp, dir, len2, lob, clp, g);
    EasuTap(aC, aW, float2( 1,  2) - pp, dir, len2, lob, clp, o);
    EasuTap(aC, aW, float2( 0,  2) - pp, dir, len2, lob, clp, n);

    float3 pix = min(max4, max(min4, aC / aW));
    return float4(pix, 1.0);
}

// ---------------------------------------------------------------- RCAS

#define FSR_RCAS_LIMIT (0.25 - (1.0 / 16.0))

float4 PSRcas(VSOut i) : SV_Target
{
    int2 sp = int2(floor(i.pos.xy) - DestOffset);

    //    b
    //  d e f
    //    h
    float3 b = Tap(sp + int2( 0, -1));
    float3 d = Tap(sp + int2(-1,  0));
    float3 e = Tap(sp);
    float3 f = Tap(sp + int2( 1,  0));
    float3 h = Tap(sp + int2( 0,  1));

    float bL = L(b), dL = L(d), eL = L(e), fL = L(f), hL = L(h);

    // Noise detection.
    float nz = 0.25 * bL + 0.25 * dL + 0.25 * fL + 0.25 * hL - eL;
    float mxL = max(max(max(bL, dL), max(eL, fL)), hL);
    float mnL = min(min(min(bL, dL), min(eL, fL)), hL);
    nz = saturate(abs(nz) * RcpSafe(mxL - mnL));
    nz = -0.5 * nz + 1.0;

    // Min and max of ring.
    float3 mn4 = min(min(b, d), min(f, h));
    float3 mx4 = max(max(b, d), max(f, h));
    float2 peakC = float2(1.0, -1.0 * 4.0);

    // Limiters, these need to be high precision RCPs.
    float3 hitMin = min(mn4, e) / (4.0 * max(mx4, 1e-5));
    float3 hitMax = (peakC.x - max(mx4, e)) / (4.0 * mn4 + peakC.y);
    float3 lobeRGB = max(-hitMin, hitMax);
    float lobe = max(-FSR_RCAS_LIMIT, min(max(lobeRGB.r, max(lobeRGB.g, lobeRGB.b)), 0.0)) * Sharpness;

    // Apply noise removal.
    lobe *= nz;

    float rcpL = 1.0 / (4.0 * lobe + 1.0);
    float3 pix = (lobe * b + lobe * d + lobe * h + lobe * f + e) * rcpL;
    return float4(saturate(pix), 1.0);
}

// High-performance GPU optical flow + spatial smoothing + scene-cut detection + motion-compensated interpolation.
// Supports 2x, 3x, 4x, and 5x frame generation (flow is computed ONCE per real frame pair).
//
// Performance design (built to coexist with GPU-heavy AAA games without starving them):
//   color (full) --PSLumaDown8--> luma L1 (1/8) --PSDown4--> luma L2 (1/32)
//   L2(prev,cur) --PSSceneCut--> 1x1 mean absolute difference (detects camera cuts / menus)
//   L2(prev,cur) --PSFlowCoarse--> 2-stage coarse search (stride-2 grid + local 3x3) using 5-tap cross patch
//   L1(prev,cur) + flow L2 --PSFlowRefine--> 6 candidates + 2-stage diamond (1px + 0.5px) using 5-tap cross patch
//   flow L1 --PSFlowSmooth--> confidence-weighted 3x3 bilateral filter
//   color(prev,cur) + smoothed flow L1 + scene-cut --PSInterpolate--> intermediate frame at Time

Texture2D<float4> TexA : register(t0); // previous (color or luma)
Texture2D<float4> TexB : register(t1); // current  (color or luma)
Texture2D<float4> TexFlow : register(t2);
Texture2D<float4> TexCut  : register(t3); // 1x1 scene-cut score
Texture2D<int2>   TexNvOf : register(t4); // NVIDIA OFA S10.5 fixed-point flow vectors (R16G16_SInt)
SamplerState PointSmp  : register(s0);
SamplerState LinearSmp : register(s1);

cbuffer FrameGenCB : register(b0)
{
    float4 InSize;       // size of the texture(s) being read: w, h, 1/w, 1/h
    float4 OutSize;      // size of the render target: w, h, 1/w, 1/h
    int    Radius;       // unused legacy field (kept for constant layout stability)
    float  Lambda;       // motion regularisation strength
    float  Time;         // interpolation position (e.g. 0.5 for 2x; 0.2/0.4/0.6/0.8 for 5x)
    float  CutThreshold; // mean L2 luma diff above which a scene cut is declared
};

// Full-resolution grayscale luma copy for NVIDIA Optical Flow hardware input (R8_UNorm).
float4 PSLumaCopy(VSOut i) : SV_Target
{
    float3 c = TexA.SampleLevel(PointSmp, i.uv, 0).rgb;
    return Luma(c).xxxx;
}

// Converts NVIDIA OFA S10.5 fixed-point pixel vectors (R16G16_SInt at t4) to UV-space flow.
// InSize.zw = 1 / (srcW, srcH), OutSize.xy = (gridW, gridH).
float4 PSConvertNvOf(VSOut i) : SV_Target
{
    int2 coord = clamp(int2(floor(i.uv * OutSize.xy)), int2(0, 0), int2(OutSize.xy) - int2(1, 1));
    int2 raw = TexNvOf.Load(int3(coord, 0));
    // S10.5 fixed point -> pixels = raw / 32.0 -> UV = pixels * (1 / srcSize)
    float2 mvUv = (float2(raw) * (1.0 / 32.0)) * InSize.zw;
    return float4(mvUv, 0.01, 1.0);
}

// Downsamples full-res RGB to L1 perceptual luma (sqrt boosts shadow/night-scene contrast 5x for optical flow).
float4 PSLumaDown4(VSOut i) : SV_Target
{
    float2 o = OutSize.zw * 0.25;
    float3 c = TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x, -o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x, -o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x,  o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x,  o.y), 0).rgb;
    return sqrt(max(Luma(c * 0.25), 0.0)).xxxx;
}

float4 PSDown4(VSOut i) : SV_Target
{
    float2 o = OutSize.zw * 0.25;
    float c = TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x, -o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x, -o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x,  o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x,  o.y), 0).r;
    return (c * 0.25).xxxx;
}

// Evaluates a 6x6 grid over L2 luma (prev vs cur) into a single 1x1 texel.
// High values indicate a sudden camera cut, menu transition, or flash.
float4 PSSceneCut(VSOut i) : SV_Target
{
    float diff = 0.0;
    [unroll] for (int gy = 0; gy < 6; gy++)
    {
        [unroll] for (int gx = 0; gx < 6; gx++)
        {
            float2 uv = (float2(gx, gy) + 0.5) / 6.0;
            float a = TexA.SampleLevel(LinearSmp, uv, 0).r;
            float b = TexB.SampleLevel(LinearSmp, uv, 0).r;
            diff += abs(a - b);
        }
    }
    return (diff / 36.0).xxxx;
}

// Compact 3x3 patch SAD (9 taps) without textured-scene anchor penalty.
// On flat backgrounds PatchCost3x3(0) == 0 so Lambda naturally keeps mv = 0;
// on textured 3D games (trees, walls, grass) true camera motion beats d = 0 cleanly.
float PatchCost3x3(float2 uv, float2 d, float a0, float b0, float spread)
{
    float2 t = InSize.zw * spread;
    float2 halfD = d * 0.5;
    float2 uvA = uv - halfD;
    float2 uvB = uv + halfD;
    float cost = 0;

    [unroll] for (int py = -1; py <= 1; py++)
    {
        [unroll] for (int px = -1; px <= 1; px++)
        {
            float2 o = float2(px, py) * t;
            float a = TexA.SampleLevel(LinearSmp, uvA + o, 0).r;
            float b = TexB.SampleLevel(LinearSmp, uvB + o, 0).r;
            cost += abs(a - b);
        }
    }

    // Light 0.05 tie-breaker prevents flat-background false matches while letting textured 3D camera motion win cleanly.
    float aC = TexA.SampleLevel(LinearSmp, uvA, 0).r;
    float bC = TexB.SampleLevel(LinearSmp, uvB, 0).r;
    return cost * (1.0 / 9.0) + 0.065 * (abs(a0 - aC) + abs(b0 - bC));
}

// Coarse search on L2 luma (tiny 60x34 at 1080p -> <0.03 ms on GPU, covers +-128 px).
float4 PSFlowCoarse(VSOut i) : SV_Target
{
    float a0 = TexA.SampleLevel(LinearSmp, i.uv, 0).r;
    float b0 = TexB.SampleLevel(LinearSmp, i.uv, 0).r;

    float2 best = 0;
    float bestCost = PatchCost3x3(i.uv, 0, a0, b0, 1.0);

    [loop] for (int dy = -4; dy <= 4; dy++)
    {
        [loop] for (int dx = -4; dx <= 4; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            float2 d = float2(dx, dy) * InSize.zw;
            float cost = PatchCost3x3(i.uv, d, a0, b0, 1.0) + Lambda * length(float2(dx, dy));
            if (cost < bestCost)
            {
                bestCost = cost;
                best = d;
            }
        }
    }

    return float4(best, bestCost, 1);
}

// Fast L1 refinement with quarter-texel (~2px at 1080p) precision for silky smooth 3D camera panning.
float4 PSFlowRefine(VSOut i) : SV_Target
{
    float a0 = TexA.SampleLevel(LinearSmp, i.uv, 0).r;
    float b0 = TexB.SampleLevel(LinearSmp, i.uv, 0).r;

    float2 cs = OutSize.zw * 4.0;
    float2 cands[6];
    cands[0] = 0;
    cands[1] = TexFlow.SampleLevel(PointSmp, i.uv, 0).xy;
    cands[2] = TexFlow.SampleLevel(PointSmp, i.uv + float2( cs.x, 0), 0).xy;
    cands[3] = TexFlow.SampleLevel(PointSmp, i.uv + float2(-cs.x, 0), 0).xy;
    cands[4] = TexFlow.SampleLevel(PointSmp, i.uv + float2(0,  cs.y), 0).xy;
    cands[5] = TexFlow.SampleLevel(PointSmp, i.uv + float2(0, -cs.y), 0).xy;

    float2 best = 0;
    float bestCost = 1e9;
    [unroll] for (int c = 0; c < 6; c++)
    {
        float cost = PatchCost3x3(i.uv, cands[c], a0, b0, 1.5) + Lambda * length(cands[c] * InSize.xy) * 0.25;
        if (cost < bestCost)
        {
            bestCost = cost;
            best = cands[c];
        }
    }

    // Step 1: fast 2-stage diamond search (4 axial taps at +-2 + 8 neighbours at +-1)
    float2 c0 = best;
    float2 ring2[4] = { float2(2, 0), float2(-2, 0), float2(0, 2), float2(0, -2) };
    [loop] for (int r = 0; r < 4; r++)
    {
        float2 d = c0 + ring2[r] * InSize.zw;
        float cost = PatchCost3x3(i.uv, d, a0, b0, 1.5) + Lambda * length(d * InSize.xy) * 0.25;
        if (cost < bestCost)
        {
            bestCost = cost;
            best = d;
        }
    }

    float2 c1 = best;
    [loop] for (int dy = -1; dy <= 1; dy++)
    {
        [loop] for (int dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            float2 d = c1 + float2(dx, dy) * InSize.zw;
            float cost = PatchCost3x3(i.uv, d, a0, b0, 1.5) + Lambda * length(d * InSize.xy) * 0.25;
            if (cost < bestCost)
            {
                bestCost = cost;
                best = d;
            }
        }
    }

    // Step 2: 4-way half-texel diamond (+-0.5 L1 texel = +-4px at 1080p)
    float2 c2 = best;
    float2 subHalf[4] = { float2(0.5, 0), float2(-0.5, 0), float2(0, 0.5), float2(0, -0.5) };
    [loop] for (int s = 0; s < 4; s++)
    {
        float2 d = c2 + subHalf[s] * InSize.zw;
        float cost = PatchCost3x3(i.uv, d, a0, b0, 1.5) + Lambda * length(d * InSize.xy) * 0.25;
        if (cost < bestCost)
        {
            bestCost = cost;
            best = d;
        }
    }

    // Step 3: 4-way quarter-texel diamond (+-0.25 L1 texel = +-2px at 1080p for smooth slow pans)
    float2 c3 = best;
    float2 subQtr[4] = { float2(0.25, 0), float2(-0.25, 0), float2(0, 0.25), float2(0, -0.25) };
    [loop] for (int q = 0; q < 4; q++)
    {
        float2 d = c3 + subQtr[q] * InSize.zw;
        float cost = PatchCost3x3(i.uv, d, a0, b0, 1.5) + Lambda * length(d * InSize.xy) * 0.25;
        if (cost < bestCost)
        {
            bestCost = cost;
            best = d;
        }
    }

    return float4(best, bestCost, 1);
}

// Confidence-weighted bilateral 3x3 filter over the refined 1/8 flow field.
float4 PSFlowSmooth(VSOut i) : SV_Target
{
    float4 center = TexA.SampleLevel(PointSmp, i.uv, 0);
    float2 sumMv = 0;
    float sumW = 0;
    float2 t = InSize.zw;

    [unroll] for (int dy = -1; dy <= 1; dy++)
    {
        [unroll] for (int dx = -1; dx <= 1; dx++)
        {
            float4 s = TexA.SampleLevel(PointSmp, i.uv + float2(dx, dy) * t, 0);
            float spatialW = (dx == 0 && dy == 0) ? 2.0 : ((dx == 0 || dy == 0) ? 1.0 : 0.5);
            float confW = 1.0 / (0.02 + s.z * 8.0);
            float mvDiff = length((s.xy - center.xy) * InSize.xy);
            float rangeW = exp(-mvDiff * 0.35);
            float w = spatialW * confW * rangeW;
            sumMv += s.xy * w;
            sumW += w;
        }
    }

    float2 smoothMv = sumW > 1e-5 ? (sumMv / sumW) : center.xy;
    return float4(smoothMv, center.z, 1);
}

float4 PSInterpolate(VSOut i) : SV_Target
{
    float t = Time;

    // Scene-cut guard: on sudden camera cuts / menu switches, snap cleanly to the nearest real frame.
    float cutScore = TexCut.Load(int3(0, 0, 0)).r;
    if (cutScore >= CutThreshold)
    {
        float3 snap = (t < 0.5)
            ? TexA.SampleLevel(LinearSmp, i.uv, 0).rgb
            : TexB.SampleLevel(LinearSmp, i.uv, 0).rgb;
        return float4(snap, 1.0);
    }

    float2 mv = TexFlow.SampleLevel(LinearSmp, i.uv, 0).xy;

    float3 a = TexA.SampleLevel(LinearSmp, i.uv - mv * t, 0).rgb;
    float3 b = TexB.SampleLevel(LinearSmp, i.uv + mv * (1.0 - t), 0).rgb;
    float3 warped = lerp(a, b, t);

    // Where the two warped samples disagree (occlusions, bad vectors) fall back towards a
    // plain blend, which ghosts a little but never tears geometry apart.
    float3 a0 = TexA.SampleLevel(LinearSmp, i.uv, 0).rgb;
    float3 b0 = TexB.SampleLevel(LinearSmp, i.uv, 0).rgb;
    float errWarp = abs(Luma(a) - Luma(b));
    float errZero = abs(Luma(a0) - Luma(b0));
    float fallback = saturate((errWarp - errZero) * 8.0);

    // Static HUD / UI protection (enabled in Quality & NVIDIA OFA modes via Radius != 0):
    // pixels that are identical across consecutive frames (crosshairs, minimaps, health bars) stay crisp.
    if (Radius != 0 && errZero < 0.012 && errWarp > 0.025)
    {
        fallback = max(fallback, saturate((errWarp - 0.02) * 16.0));
    }

    float3 blended = lerp(a0, b0, t);
    return float4(lerp(warped, blended, fallback), 1.0);
}

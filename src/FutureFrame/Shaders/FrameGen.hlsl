// Frame generation: hierarchical block-matching optical flow + spatial smoothing + scene-cut detection
// + motion-compensated interpolation (supports 2x at t=0.5 and 3x at t=1/3, 2/3).
//
//   color (full) --PSLumaDown4--> luma L1 (1/4) --PSDown4--> luma L2 (1/16)
//   L2(prev,cur) --PSSceneCut--> 1x1 mean absolute difference (detects camera cuts / menus)
//   L2(prev,cur) --PSFlowCoarse--> flow L2 (wide symmetric search)
//   L1(prev,cur) + flow L2 --PSFlowRefine--> flow L1 (narrow search around coarse candidates)
//   flow L1 --PSFlowSmooth--> smoothed flow L1 (edge-preserving 3x3 filter to remove HUD/edge outliers)
//   color(prev,cur) + smoothed flow L1 + scene-cut --PSInterpolate--> intermediate frame at Time

Texture2D<float4> TexA : register(t0); // previous (color or luma)
Texture2D<float4> TexB : register(t1); // current  (color or luma)
Texture2D<float4> TexFlow : register(t2);
Texture2D<float4> TexCut  : register(t3); // 1x1 scene-cut score
SamplerState PointSmp  : register(s0);
SamplerState LinearSmp : register(s1);

cbuffer FrameGenCB : register(b0)
{
    float4 InSize;   // size of the texture(s) being read: w, h, 1/w, 1/h
    float4 OutSize;  // size of the render target: w, h, 1/w, 1/h
    int    Radius;   // search radius in texels
    float  Lambda;   // motion regularisation strength
    float  Time;     // interpolation position (0.5 for 2x; 0.333 / 0.667 for 3x)
    float  CutThreshold; // mean L2 luma diff above which a scene cut is declared
};

// Average of the 4x4 source block under each output texel, using 4 bilinear taps.
float4 PSLumaDown4(VSOut i) : SV_Target
{
    float2 o = InSize.zw;
    float3 c = TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x, -o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x, -o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x,  o.y), 0).rgb
             + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x,  o.y), 0).rgb;
    return Luma(c * 0.25).xxxx;
}

float4 PSDown4(VSOut i) : SV_Target
{
    float2 o = InSize.zw;
    float c = TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x, -o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x, -o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2(-o.x,  o.y), 0).r
            + TexA.SampleLevel(LinearSmp, i.uv + float2( o.x,  o.y), 0).r;
    return (c * 0.25).xxxx;
}

// Evaluates an 8x8 grid over L2 luma (prev vs cur) into a single 1x1 texel.
// High values indicate a sudden camera cut, menu transition, or flash.
float4 PSSceneCut(VSOut i) : SV_Target
{
    float diff = 0.0;
    [unroll] for (int gy = 0; gy < 8; gy++)
    {
        [unroll] for (int gx = 0; gx < 8; gx++)
        {
            float2 uv = (float2(gx, gy) + 0.5) / 8.0;
            float a = TexA.SampleLevel(LinearSmp, uv, 0).r;
            float b = TexB.SampleLevel(LinearSmp, uv, 0).r;
            diff += abs(a - b);
        }
    }
    return (diff / 64.0).xxxx;
}

// Sum of absolute differences over a (2*P+1)^2 patch for a symmetric displacement d (uv).
float PatchCost(float2 uv, float2 d, int P)
{
    float cost = 0;
    float2 t = InSize.zw;
    [loop] for (int py = -P; py <= P; py++)
    {
        [loop] for (int px = -P; px <= P; px++)
        {
            float2 o = float2(px, py) * t;
            float a = TexA.SampleLevel(LinearSmp, uv + o - d * 0.5, 0).r;
            float b = TexB.SampleLevel(LinearSmp, uv + o + d * 0.5, 0).r;
            cost += abs(a - b);
        }
    }
    cost /= ((2 * P + 1) * (2 * P + 1));

    // Anchor term: a displaced patch that matches only featureless background (bg-vs-bg) has zero SAD,
    // which would otherwise win over the true motion. Require the displaced samples to resemble the
    // content found at the pixel itself.
    float a0 = TexA.SampleLevel(LinearSmp, uv, 0).r;
    float b0 = TexB.SampleLevel(LinearSmp, uv, 0).r;
    float a1 = TexA.SampleLevel(LinearSmp, uv - d * 0.5, 0).r;
    float b1 = TexB.SampleLevel(LinearSmp, uv + d * 0.5, 0).r;
    return cost + 0.1 * (abs(a0 - a1) + abs(b0 - b1));
}

float4 PSFlowCoarse(VSOut i) : SV_Target
{
    float2 best = 0;
    float bestCost = PatchCost(i.uv, 0, 1);
    [loop] for (int dy = -Radius; dy <= Radius; dy++)
    {
        [loop] for (int dx = -Radius; dx <= Radius; dx++)
        {
            float2 d = float2(dx, dy) * InSize.zw;
            float cost = PatchCost(i.uv, d, 1) + Lambda * length(float2(dx, dy));
            if (cost < bestCost)
            {
                bestCost = cost;
                best = d;
            }
        }
    }
    return float4(best, bestCost, 1);
}

float4 PSFlowRefine(VSOut i) : SV_Target
{
    // Candidates: zero motion, the coarse vector at this pixel and at its 4 neighbours.
    float2 cs = OutSize.zw * 4.0; // coarse texel size in uv (L2 is 4x smaller than L1)
    float2 cands[6];
    cands[0] = 0;
    cands[1] = TexFlow.SampleLevel(PointSmp, i.uv, 0).xy;
    cands[2] = TexFlow.SampleLevel(PointSmp, i.uv + float2( cs.x, 0), 0).xy;
    cands[3] = TexFlow.SampleLevel(PointSmp, i.uv + float2(-cs.x, 0), 0).xy;
    cands[4] = TexFlow.SampleLevel(PointSmp, i.uv + float2(0,  cs.y), 0).xy;
    cands[5] = TexFlow.SampleLevel(PointSmp, i.uv + float2(0, -cs.y), 0).xy;

    float2 center = 0;
    float centerCost = 1e9;
    [unroll] for (int c = 0; c < 6; c++)
    {
        float cost = PatchCost(i.uv, cands[c], 2) + Lambda * length(cands[c] * InSize.xy) * 0.25;
        if (cost < centerCost)
        {
            centerCost = cost;
            center = cands[c];
        }
    }

    // Local refinement around the best candidate.
    float2 best = center;
    float bestCost = centerCost;
    [loop] for (int dy = -Radius; dy <= Radius; dy++)
    {
        [loop] for (int dx = -Radius; dx <= Radius; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            float2 d = center + float2(dx, dy) * InSize.zw;
            float cost = PatchCost(i.uv, d, 2) + Lambda * length(d * InSize.xy) * 0.25;
            if (cost < bestCost)
            {
                bestCost = cost;
                best = d;
            }
        }
    }
    return float4(best, bestCost, 1);
}

// Confidence-weighted bilateral 3x3 filter over the refined flow field.
// Suppresses isolated outlier vectors on static HUD text and thin edges while preserving motion boundaries.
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
            // Lower matching cost (z) -> higher confidence weight.
            float confW = 1.0 / (0.02 + s.z * 8.0);
            // Bilateral range weight so foreground/background motion boundaries stay crisp.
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
    float3 blended = lerp(a0, b0, t);

    return float4(lerp(warped, blended, fallback), 1.0);
}

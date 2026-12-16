// Frame generation: hierarchical block-matching optical flow + motion-compensated interpolation.
//
//   color (full) --PSLumaDown4--> luma L1 (1/4) --PSDown4--> luma L2 (1/16)
//   L2(prev,cur) --PSFlowCoarse--> flow L2   (wide symmetric search)
//   L1(prev,cur) + flow L2 --PSFlowRefine--> flow L1 (narrow search around the coarse vector)
//   color(prev,cur) + flow L1 --PSInterpolate--> middle frame
//
// Flow vectors are stored in UV units and describe the motion from the previous to the
// current frame. The search is symmetric around the pixel being generated, i.e. for a pixel
// x of the middle frame we look for d minimising |prev(x - d/2) - cur(x + d/2)|, which yields
// a hole-free vector field directly on the interpolated frame's grid.

Texture2D<float4> TexA : register(t0); // previous (color or luma)
Texture2D<float4> TexB : register(t1); // current  (color or luma)
Texture2D<float4> TexFlow : register(t2);
SamplerState PointSmp  : register(s0);
SamplerState LinearSmp : register(s1);

cbuffer FrameGenCB : register(b0)
{
    float4 InSize;   // size of the texture(s) being read: w, h, 1/w, 1/h
    float4 OutSize;  // size of the render target: w, h, 1/w, 1/h
    int    Radius;   // search radius in texels
    float  Lambda;   // motion regularisation strength
    float  Time;     // interpolation position (0.5 = middle)
    float  Pad;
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

float4 PSInterpolate(VSOut i) : SV_Target
{
    float2 mv = TexFlow.SampleLevel(LinearSmp, i.uv, 0).xy;
    float t = Time;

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

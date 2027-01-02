// GPU optical flow, scene-cut detection and motion-compensated interpolation (2x-5x and adaptive).
//
//   color --PSLumaDown4--> L1 --PSDown4--> L2 --PSDown4--> L3        luma pyramid of each real frame
//   Motion, once per real pair, anchored on each of the two frames:
//     NVIDIA OFA : hardware vectors --PSConvertNvOf--> flow
//     HLSL       : L3 --PSFlowCoarse--> L2 --PSFlowRefine--> L1 --PSFlowRefine--> flow
//   flow --PSFlowSmooth--> outlier-resistant flow --PSSceneCut--> 1x1 matching error
//   color --PSStaticMask--> blocks that are the same in both frames (page around a video, HUD, black bars)
//   For every generated frame:
//     PSFlowProject : picks, per 4x4 block, the motion that lands on that block at Time
//     PSInterpolate : full-resolution warp, one-sided where one of the frames is occluded

Texture2D<float4> TexA : register(t0); // previous (color or luma)
Texture2D<float4> TexB : register(t1); // current  (color or luma)
Texture2D<float4> TexFlow : register(t2); // motion anchored on the previous frame (or the flow being refined)
Texture2D<float4> TexCut  : register(t3); // 1x1 scene-cut score
Texture2D<int2>   TexNvOf : register(t4); // NVIDIA OFA S10.5 fixed-point flow vectors (R16G16_SInt)
Texture2D<float4> TexFlowB : register(t5); // motion anchored on the current frame
Texture2D<float4> TexProj  : register(t6); // motion projected to the output time
Texture2D<float4> TexStatic : register(t7); // 1 where nothing changed between both frames
SamplerState PointSmp  : register(s0);
SamplerState LinearSmp : register(s1);

cbuffer FrameGenCB : register(b0)
{
    float4 InSize;       // size of the texture(s) being read: w, h, 1/w, 1/h
    float4 OutSize;      // size of the render target: w, h, 1/w, 1/h
    float  Anchor;       // where the motion is anchored: 0 = previous frame, 1 = current frame
    float  Lambda;       // motion regularisation strength
    float  Time;         // interpolation position (e.g. 0.5 for 2x; 0.2/0.4/0.6/0.8 for 5x)
    float  CutThreshold; // matching error above which a scene cut is declared
};

// Full-resolution grayscale luma copy for NVIDIA Optical Flow hardware input (R8_UNorm).
float4 PSLumaCopy(VSOut i) : SV_Target
{
    float3 c = TexA.SampleLevel(PointSmp, i.uv, 0).rgb;
    return Luma(c).xxxx;
}

// Full-resolution matching error of one 4x4 OFA block (and its border) displaced by d. t0/t1 = PSLumaCopy of each frame.
float BlockCost(float2 uv, float2 d)
{
    float2 uvA = uv - d * Anchor, uvB = uv + d * (1.0 - Anchor);
    float cost = 0;
    [unroll] for (int k = 0; k < 16; k++)
    {
        float2 o = (float2(k & 3, k >> 2) - 1.5) * 1.5 * InSize.zw;
        cost += abs(sqrt(TexA.SampleLevel(LinearSmp, uvA + o, 0).r) - sqrt(TexB.SampleLevel(LinearSmp, uvB + o, 0).r));
    }
    return cost * (1.0 / 16.0);
}

// Converts NVIDIA OFA S10.5 fixed-point pixel vectors (R16G16_SInt at t4) to UV-space flow.
// InSize.zw = 1 / (srcW, srcH), OutSize.xy = (gridW, gridH).
float4 PSConvertNvOf(VSOut i) : SV_Target
{
    int2 coord = clamp(int2(floor(i.uv * OutSize.xy)), int2(0, 0), int2(OutSize.xy) - int2(1, 1));
    int2 raw = TexNvOf.Load(int3(coord, 0));
    // S10.5 fixed point -> pixels = raw / 32.0 -> UV = pixels * (1 / srcSize)
    // Every flow texture stores previous -> current motion, so the backward pass (Anchor = 1) is negated.
    float2 mvUv = (float2(raw) * (1.0 / 32.0)) * InSize.zw * (1.0 - 2.0 * Anchor);

    // In textureless areas (sky, walls) the hardware reports arbitrary vectors, which would compete with the real motion
    // of the objects crossing them. A block that looks just as good standing still is standing still.
    float moved = BlockCost(i.uv, mvUv);
    float still = BlockCost(i.uv, 0);
    return still < 0.008 && still <= moved + 0.006 ? float4(0, 0, still, 1.0) : float4(mvUv, moved, 1.0);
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

// 1 where an 8x8 pixel area is the same in both frames (apart from video noise).
float4 PSStaticMask(VSOut i) : SV_Target
{
    float change = 0;
    [unroll] for (int k = 0; k < 16; k++)
    {
        float2 uv = i.uv + (float2(k & 3, k >> 2) - 1.5) * 2.0 * InSize.zw;
        float3 d = abs(TexA.SampleLevel(LinearSmp, uv, 0).rgb - TexB.SampleLevel(LinearSmp, uv, 0).rgb);
        change = max(change, max(d.r, max(d.g, d.b)));
    }
    return change < 0.02 ? 1.0 : 0.0;
}

// How badly the motion-compensated frames match, relative to comparing unrelated parts of them.
// Close to 0 for any camera or object motion, close to 1 when the scene was replaced.
float4 PSSceneCut(VSOut i) : SV_Target
{
    float matched = 0.0;
    float unrelated = 0.0;
    float changed = 0.0;
    float lost = 0.0;
    float2 cell;
    TexFlow.GetDimensions(cell.x, cell.y);
    cell = 1.0 / cell;
    // Wider than the patches of the motion search, which finds a small look-alike for almost anything.
    float2 reach = float2(InSize.y * InSize.z, 1.0) * 0.02;
    [loop] for (int gy = 0; gy < 12; gy++)
    {
        [loop] for (int gx = 0; gx < 20; gx++)
        {
            float2 uv = (float2(gx, gy) + 0.5) / float2(20.0, 12.0);
            // Only what changed is judged: the still page around a video would otherwise hide the cuts of the video.
            [branch] if (TexStatic.SampleLevel(PointSmp, uv, 0).r > 0.5) continue;
            changed += 1.0;
            float2 mv = TexFlow.SampleLevel(PointSmp, uv, 0).xy;
            lost += length((TexFlowB.SampleLevel(PointSmp, uv + mv, 0).xy - mv) / cell) > 1.0 ? 1.0 : 0.0;
            float2 other = frac(uv + float2(0.37, 0.29));
            [unroll] for (int k = 0; k < 5; k++)
            {
                float2 o = float2((k & 1) ? k - 2 : 0, (k & 1) ? 0 : (k == 0 ? 0 : k - 3)) * reach;
                float a = TexA.SampleLevel(LinearSmp, uv + o, 0).r;
                matched += abs(a - TexB.SampleLevel(LinearSmp, uv + mv + o, 0).r);
                unrelated += abs(a - TexB.SampleLevel(LinearSmp, other + o, 0).r);
            }
        }
    }
    // The constant (1% luma per sample) keeps flat or nearly black scenes from looking like a cut.
    if (changed < 8.0) return 0.0;
    float score = matched / (unrelated + 0.05 * changed);
    // The HLSL search finds a look-alike for almost anything, but after a cut going there and back leads elsewhere.
    lost /= changed;
    return float4(score * lerp(1.0, 5.0, saturate((lost - 0.79) * 5.0)), lost, 0, 1);
}

// Mean absolute difference of a 3x3 patch displaced by d around the anchor.
float PatchCost(float2 uv, float2 d, float spread)
{
    float2 t = InSize.zw * spread;
    float2 uvA = uv - d * Anchor;
    float2 uvB = uv + d * (1.0 - Anchor);
    float cost = 0;
    [unroll] for (int k = 0; k < 9; k++)
    {
        float2 o = float2(k % 3 - 1, k / 3 - 1) * t;
        cost += abs(TexA.SampleLevel(LinearSmp, uvA + o, 0).r - TexB.SampleLevel(LinearSmp, uvB + o, 0).r);
    }
    return cost * (1.0 / 9.0);
}

// Exhaustive search on the smallest pyramid level.
float4 PSFlowCoarse(VSOut i) : SV_Target
{
    float2 best = 0;
    float bestCost = PatchCost(i.uv, 0, 1.0);

    [loop] for (int dy = -4; dy <= 4; dy++)
    {
        [loop] for (int dx = -5; dx <= 5; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            float2 d = float2(dx, dy) * InSize.zw;
            float cost = PatchCost(i.uv, d, 1.0) + Lambda * length(float2(dx, dy));
            if (cost < bestCost) { bestCost = cost; best = d; }
        }
    }
    return float4(best, bestCost, 1);
}

void TryVector(float2 uv, float2 d, float2 guide, inout float2 best, inout float bestCost)
{
    float cost = PatchCost(uv, d, 1.0) + PatchCost(uv, d, 2.0) + Lambda * length((d - guide) * InSize.xy);
    if (cost < bestCost) { bestCost = cost; best = d; }
}

// Refines the next-smaller level: best of the surrounding coarse vectors, then shrinking steps down to 1/8 texel.
// Departing from the guide costs a little, so flat or repetitive areas follow their surroundings instead of noise.
float4 PSFlowRefine(VSOut i) : SV_Target
{
    float2 cs;
    TexFlow.GetDimensions(cs.x, cs.y);
    cs = 1.0 / cs;

    float2 near9[9];
    [unroll] for (int k = 0; k < 9; k++)
        near9[k] = TexFlow.SampleLevel(PointSmp, i.uv + float2(k % 3 - 1, k / 3 - 1) * cs, 0).xy;
    float2 guide = near9[4];
    float bestSum = 1e9;
    [unroll] for (int a = 0; a < 9; a++)
    {
        float sum = 0;
        [unroll] for (int b = 0; b < 9; b++)
            sum += min(length((near9[a] - near9[b]) * InSize.xy), 16.0);
        if (sum < bestSum) { bestSum = sum; guide = near9[a]; }
    }

    float2 best = guide;
    float bestCost = 1e9;
    TryVector(i.uv, guide, guide, best, bestCost);
    TryVector(i.uv, 0, guide, best, bestCost);
    [loop] for (int c = 0; c < 9; c++)
    {
        // Most neighbours repeat a vector that was already evaluated.
        [branch] if (length((near9[c] - best) * InSize.xy) > 0.3 && length((near9[c] - guide) * InSize.xy) > 0.3)
            TryVector(i.uv, near9[c], guide, best, bestCost);
    }

    static const float2 Ring[8] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                                    float2(1, 1), float2(-1, 1), float2(1, -1), float2(-1, -1) };
    float stepSize = 2.0;
    [loop] for (int s = 0; s < 5; s++)
    {
        float2 centre = best;
        int taps = s < 2 ? 8 : 4; // diagonals only matter for the large steps
        [loop] for (int r = 0; r < taps; r++)
            TryVector(i.uv, centre + Ring[r] * stepSize * InSize.zw, guide, best, bestCost);
        stepSize *= 0.5;
    }
    return float4(best, bestCost * 0.5, 1);
}

// Confidence-weighted bilateral 3x3 filter: removes isolated wrong vectors, keeps object borders.
float4 PSFlowSmooth(VSOut i) : SV_Target
{
    float4 s[9];
    [unroll] for (int k = 0; k < 9; k++)
        s[k] = TexA.SampleLevel(PointSmp, i.uv + float2(k % 3 - 1, k / 3 - 1) * InSize.zw, 0);

    // The vector closest to all its neighbours (vector median) is the reference, so an outlier cannot protect itself.
    float4 pivot = s[4];
    float bestSum = 1e9;
    [unroll] for (int a = 0; a < 9; a++)
    {
        float sum = (a == 4) ? -0.5 : 0.0;
        [unroll] for (int b = 0; b < 9; b++)
            sum += min(length((s[a].xy - s[b].xy) * InSize.xy), 4.0);
        if (sum < bestSum) { bestSum = sum; pivot = s[a]; }
    }

    float2 sumMv = 0;
    float sumW = 0;
    [unroll] for (int m = 0; m < 9; m++)
    {
        float w = exp(-length((s[m].xy - pivot.xy) * InSize.xy) * 2.0) / (0.02 + s[m].z * 8.0);
        sumMv += s[m].xy * w;
        sumW += w;
    }
    return float4(sumMv / sumW, pivot.z, 1);
}

float LumaAt(Texture2D<float4> tex, float2 uv)
{
    return sqrt(Luma(tex.SampleLevel(LinearSmp, uv, 0).rgb));
}

// How far (in source pixels, 0-4) the motion measured at both ends of mv is from mv itself.
// The smaller of the two ends counts: at an occlusion border only one frame shows the surface.
float2 EndMismatch(float2 uv, float2 mv)
{
    float2 srcSize = InSize.xy;
    float eA = length((TexFlow.SampleLevel(PointSmp, uv - mv * Time, 0).xy - mv) * srcSize);
    float eB = length((TexFlowB.SampleLevel(PointSmp, uv + mv * (1.0 - Time), 0).xy - mv) * srcSize);
    return min(float2(eA, eB), 4.0);
}

// Motion of the surroundings: the vector of a wide ring closest to all the others. xy = everything around,
// zw = leaving out what stands still (HUD, page around a video), unless that is most of it.
static const float2 Around[8] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                                  float2(0.7, 0.7), float2(-0.7, 0.7), float2(0.7, -0.7), float2(-0.7, -0.7) };
float4 SurroundingMotion(float2 uv)
{
    float2 aspect = float2(InSize.y * InSize.z, 1.0);
    float2 ring[8];
    float weight[8];
    float still = 0.0;
    [unroll] for (int r = 0; r < 8; r++)
    {
        float2 p = saturate(uv + Around[r] * aspect * 0.16);
        ring[r] = TexFlow.SampleLevel(PointSmp, p, 0).xy;
        weight[r] = TexStatic.SampleLevel(PointSmp, p, 0).r > 0.5 ? 0.0 : 1.0;
        still += 1.0 - weight[r];
    }
    float4 result = ring[0].xyxy;
    float2 bestSum = 1e9;
    [unroll] for (int a = 0; a < 8; a++)
    {
        float2 sum = float2(0, weight[a] > 0.5 ? 0.0 : 1e6);
        [unroll] for (int b = 0; b < 8; b++)
            sum += min(length((ring[a] - ring[b]) * InSize.xy), 16.0) * float2(1.0, weight[b]);
        if (sum.x < bestSum.x) { bestSum.x = sum.x; result.xy = ring[a]; }
        if (sum.y < bestSum.y) { bestSum.y = sum.y; result.zw = ring[a]; }
    }
    if (still > 4.5) result.zw = result.xy;
    return result;
}

void TryProjection(float2 uv, float2 mv, float2 background, inout float2 best, inout float bestScore)
{
    float2 uvA = uv - mv * Time, uvB = uv + mv * (1.0 - Time);
    bool insideA = all(saturate(uvA) == uvA), insideB = all(saturate(uvB) == uvB);
    float2 e = EndMismatch(uv, mv);
    float score;
    [branch] if (insideA && insideB)
    {
        float cost = 0, lo = 1.0, hi = 0.0;
        [unroll] for (int k = 0; k < 13; k++)
        {
            float2 o = (k < 9 ? float2(k % 3 - 1, k / 3 - 1) * 1.5 : Around[(k + 7) & 7] * 5.0) * InSize.zw;
            float a = LumaAt(TexA, uvA + o);
            cost += abs(a - LumaAt(TexB, uvB + o));
            lo = min(lo, a);
            hi = max(hi, a);
        }
        // Detail that matches is evidence; flat colours match anywhere.
        float evidence = saturate((hi - lo) * 8.0);
        // When two surfaces land on the same block, the one that does not follow the background is in front.
        float front = saturate(length((mv - background) * InSize.xy) * 0.5);
        score = cost * (1.0 / 13.0) + 0.02 * max(min(e.x, e.y) - 1.0, 0.0) + 0.004 * max(max(e.x, e.y) - 2.0, 0.0) - (0.004 + 0.008 * evidence) * front - 0.004 * evidence;
    }
    else
    {
        // Entering or leaving the screen: only one end shows the surface, so there is nothing to compare.
        score = 0.1 + 0.01 * (insideA ? e.x : insideB ? e.y : 8.0);
    }
    if (score < bestScore) { bestScore = score; best = mv; }
}

// Motion of whatever is visible in each 4x4 block at Time.
// xy = motion, zw = motion of the surroundings (background).
float4 PSFlowProject(VSOut i) : SV_Target
{
    float2 uv = i.uv;

    float4 surroundings = SurroundingMotion(uv);
    float2 background = surroundings.zw;
    float2 fA = TexFlow.SampleLevel(PointSmp, uv, 0).xy;
    float2 fB = TexFlowB.SampleLevel(PointSmp, uv, 0).xy;

    // Same motion all around: nothing to decide (most of the image).
    float2 nearby[48];
    float2 lo = min(fA, fB), hi = max(fA, fB);
    [unroll] for (int n = 0; n < 48; n++)
    {
        float2 o = Around[(n >> 1) & 7] * OutSize.zw * (2.5 + 2.75 * (n >> 4));
        nearby[n] = (n & 1) ? TexFlow.SampleLevel(PointSmp, uv + o, 0).xy : TexFlowB.SampleLevel(PointSmp, uv + o, 0).xy;
        lo = min(lo, nearby[n]);
        hi = max(hi, nearby[n]);
    }
    float2 landA = TexFlow.SampleLevel(PointSmp, uv - fA * Time, 0).xy;
    float2 landB = TexFlowB.SampleLevel(PointSmp, uv + fB * (1.0 - Time), 0).xy;
    lo = min(lo, min(landA, landB));
    hi = max(hi, max(landA, landB));
    float2 range = (hi - lo) * InSize.xy;
    [branch] if (max(range.x, range.y) < 1.0)
        return float4((landA + landB) * 0.5, background);

    float2 best = fA;
    float bestScore = 1e9;
    TryProjection(uv, landA, background, best, bestScore);
    TryProjection(uv, landB, background, best, bestScore);
    TryProjection(uv, background, background, best, bestScore);
    TryProjection(uv, surroundings.xy, background, best, bestScore);
    TryProjection(uv, 0, background, best, bestScore);
    // Nearby vectors: a surface that moved several blocks is found through the vectors around its landing point.
    [loop] for (int m = 0; m < 48; m++)
    {
        // Evaluating a vector already equal to the best one cannot change the result.
        [branch] if (length((nearby[m] - best) * InSize.xy) > 0.5)
            TryProjection(uv, nearby[m], background, best, bestScore);
    }
    return float4(best, background);
}

float PixelCost(float2 uv, float2 mv)
{
    float2 uvA = uv - mv * Time, uvB = uv + mv * (1.0 - Time);
    static const float2 Tap[5] = { float2(0, 0), float2(1.5, 0), float2(-1.5, 0), float2(0, 1.5), float2(0, -1.5) };
    float3 cost = 0;
    [unroll] for (int k = 0; k < 5; k++)
        cost += abs(TexA.SampleLevel(LinearSmp, uvA + Tap[k] * InSize.zw, 0).rgb - TexB.SampleLevel(LinearSmp, uvB + Tap[k] * InSize.zw, 0).rgb);
    return dot(cost, 1.0 / 15.0);
}

float4 PSInterpolate(VSOut i) : SV_Target
{
    float t = Time;
    float2 uv = i.uv;
    float3 a0 = TexA.SampleLevel(PointSmp, uv, 0).rgb;
    float3 b0 = TexB.SampleLevel(PointSmp, uv, 0).rgb;

    // Scene cut: show the nearest real frame instead of mixing two unrelated images.
    if (TexCut.Load(int3(0, 0, 0)).r >= CutThreshold)
        return float4(t < 0.5 ? a0 : b0, 1.0);

    // Motion of the pixel: where the four surrounding blocks disagree (object borders), take the one that matches best.
    float2 pw, ph;
    TexProj.GetDimensions(pw.x, pw.y);
    ph = 0.5 / pw;
    float4 q0 = TexProj.SampleLevel(PointSmp, uv + float2(-ph.x, -ph.y), 0);
    float2 q1 = TexProj.SampleLevel(PointSmp, uv + float2( ph.x, -ph.y), 0).xy;
    float2 q2 = TexProj.SampleLevel(PointSmp, uv + float2(-ph.x,  ph.y), 0).xy;
    float2 q3 = TexProj.SampleLevel(PointSmp, uv + float2( ph.x,  ph.y), 0).xy;
    float2 background = q0.zw;
    float2 spread = (max(max(q0.xy, q1), max(q2, q3)) - min(min(q0.xy, q1), min(q2, q3))) * InSize.xy;
    float2 mv = TexProj.SampleLevel(LinearSmp, uv, 0).xy;
    [branch] if (max(spread.x, spread.y) > 1.0)
    {
        float2 cand[4] = { q0.xy, q1, q2, q3 };
        float bestCost = 1e9;
        [loop] for (int c = 0; c < 4; c++)
        {
            float2 e = EndMismatch(uv, cand[c]);
            // On a tie (flat colours) the surface in front wins, as in PSFlowProject.
            float front = saturate(length((cand[c] - background) * InSize.xy) * 0.5);
            float cost = PixelCost(uv, cand[c]) + 0.01 * max(min(e.x, e.y) - 1.0, 0.0) - 0.006 * front;
            if (cost < bestCost) { bestCost = cost; mv = cand[c]; }
        }
    }

    float3 a = TexA.SampleLevel(LinearSmp, uv - mv * t, 0).rgb;
    float3 b = TexB.SampleLevel(LinearSmp, uv + mv * (1.0 - t), 0).rgb;
    float3 color = lerp(a, b, t);

    // Where the two frames disagree, one of them shows something else in front: trust the frame whose own motion agrees.
    float3 diff = abs(a - b);
    float err = max(diff.r, max(diff.g, diff.b));
    float2 match = exp(-EndMismatch(uv, mv) * 1.5) + 0.001;
    match *= float2(1.0 - t, t);
    // A sample outside the screen carries no information.
    match.x *= all(saturate(uv - mv * t) == uv - mv * t) ? 1.0 : 0.001;
    match.y *= all(saturate(uv + mv * (1.0 - t)) == uv + mv * (1.0 - t)) ? 1.0 : 0.001;
    // Nor does one that landed on the static HUD (same pixel in both frames) while this surface is moving.
    [branch] if (err > 0.025 && length(mv * InSize.xy) > 0.75)
    {
        float3 hudA = abs(a - TexB.SampleLevel(LinearSmp, uv - mv * t, 0).rgb);
        float3 hudB = abs(b - TexA.SampleLevel(LinearSmp, uv + mv * (1.0 - t), 0).rgb);
        match.x *= max(hudA.r, max(hudA.g, hudA.b)) < 0.02 ? 0.02 : 1.0;
        match.y *= max(hudB.r, max(hudB.g, hudB.b)) < 0.02 ? 0.02 : 1.0;
    }
    float3 oneSided = (a * match.x + b * match.y) / (match.x + match.y);
    color = lerp(color, oneSided, saturate(err * 12.0 - 0.3));

    // Static HUD over a moving scene: detail that did not change at all between both frames stays where it is.
    float3 d0 = abs(a0 - b0);
    float change = max(d0.r, max(d0.g, d0.b));
    float moving = saturate(length(background * InSize.xy) - 0.75);
    [branch] if (change < 0.02 && moving > 0.0)
    {
        static const float2 Tap[8] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                                       float2(3, 0), float2(-3, 0), float2(0, 3), float2(0, -3) };
        float same = 0;
        float detail = 0;
        [unroll] for (int k = 0; k < 8; k++)
        {
            float3 sa = TexA.SampleLevel(PointSmp, uv + Tap[k] * InSize.zw, 0).rgb;
            float3 sb = TexB.SampleLevel(PointSmp, uv + Tap[k] * InSize.zw, 0).rgb;
            float3 d = abs(sa - sb);
            same += max(d.r, max(d.g, d.b)) < 0.02 ? 1.0 : 0.0;
            // The outline of a HUD is in the same place in both frames; that of a passing object only in one.
            float3 edge = min(abs(sa - a0), abs(sb - b0));
            detail = max(detail, max(edge.r, max(edge.g, edge.b)));
        }
        float isHud = same >= 3.0 ? saturate((detail - 0.06) * 12.0) * moving : 0.0;
        color = lerp(color, lerp(a0, b0, t), isHud);
    }
    return float4(color, 1.0);
}

// Draws only the 4x4 blocks that differ between two captured frames, leaving out the area around the mouse cursor.
// An occlusion query on this pass tells whether anything else than the cursor changed.

Texture2D<float4> TexPrev : register(t0);
Texture2D<float4> TexNew  : register(t1);
SamplerState LinearSmp : register(s1);

cbuffer FrameChangeCB : register(b0)
{
    float4 OutSize; // w, h, 1/w, 1/h
    float4 Cursor;  // area to ignore in UV: left, top, right, bottom
};

float4 PSFrameChange(VSOut i) : SV_Target
{
    if (all(i.uv >= Cursor.xy) && all(i.uv <= Cursor.zw)) discard;
    float3 change = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 uv = i.uv + (float2(k & 1, k >> 1) - 0.5) * 0.5 * OutSize.zw;
        change += abs(TexPrev.SampleLevel(LinearSmp, uv, 0).rgb - TexNew.SampleLevel(LinearSmp, uv, 0).rgb);
    }
    if (dot(change, 1.0) < 0.0015) discard;
    return 1.0;
}

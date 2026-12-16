// Classic resamplers. Rendered with the viewport set to the destination rectangle,
// so the interpolated uv maps the whole source onto the whole destination.

Texture2D<float4> Src : register(t0);
SamplerState PointSmp  : register(s0);
SamplerState LinearSmp : register(s1);

cbuffer ScaleCB : register(b0)
{
    float4 SrcSize; // w, h, 1/w, 1/h
};

float4 PSPoint(VSOut i) : SV_Target
{
    return float4(Src.SampleLevel(PointSmp, i.uv, 0).rgb, 1.0);
}

// Preserves premultiplied alpha for compositing cached Direct2D HUD textures in pure D3D11.
float4 PSHudOverlay(VSOut i) : SV_Target
{
    return Src.SampleLevel(PointSmp, i.uv, 0);
}

float4 PSBilinear(VSOut i) : SV_Target
{
    return float4(Src.SampleLevel(LinearSmp, i.uv, 0).rgb, 1.0);
}

// Catmull-Rom bicubic using 9 bilinear taps (instead of 16 point taps).
float4 PSBicubic(VSOut i) : SV_Target
{
    float2 samplePos = i.uv * SrcSize.xy;
    float2 texPos1 = floor(samplePos - 0.5) + 0.5;
    float2 f = samplePos - texPos1;

    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);

    float2 w12 = w1 + w2;
    float2 offset12 = w2 / w12;

    float2 t0  = (texPos1 - 1.0) * SrcSize.zw;
    float2 t3  = (texPos1 + 2.0) * SrcSize.zw;
    float2 t12 = (texPos1 + offset12) * SrcSize.zw;

    float3 r = 0;
    r += Src.SampleLevel(LinearSmp, float2(t0.x,  t0.y),  0).rgb * w0.x  * w0.y;
    r += Src.SampleLevel(LinearSmp, float2(t12.x, t0.y),  0).rgb * w12.x * w0.y;
    r += Src.SampleLevel(LinearSmp, float2(t3.x,  t0.y),  0).rgb * w3.x  * w0.y;
    r += Src.SampleLevel(LinearSmp, float2(t0.x,  t12.y), 0).rgb * w0.x  * w12.y;
    r += Src.SampleLevel(LinearSmp, float2(t12.x, t12.y), 0).rgb * w12.x * w12.y;
    r += Src.SampleLevel(LinearSmp, float2(t3.x,  t12.y), 0).rgb * w3.x  * w12.y;
    r += Src.SampleLevel(LinearSmp, float2(t0.x,  t3.y),  0).rgb * w0.x  * w3.y;
    r += Src.SampleLevel(LinearSmp, float2(t12.x, t3.y),  0).rgb * w12.x * w3.y;
    r += Src.SampleLevel(LinearSmp, float2(t3.x,  t3.y),  0).rgb * w3.x  * w3.y;

    return float4(saturate(r), 1.0);
}

// Shared by every pass: a vertex-buffer-less fullscreen triangle.
// uv (0,0) = top-left of the current viewport, (1,1) = bottom-right.

struct VSOut
{
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float Luma(float3 c)
{
    return dot(c, float3(0.299, 0.587, 0.114));
}

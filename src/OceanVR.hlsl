// OceanMoon vertex stage, Unity 2017 D3D11. Keep the two original wave UV
// channels and the native fragment shader. The VR mesh supplies a signed
// cross-track distance in uv.z and negative along-track distance in uv.w.
// Interpolate both over the surface BEFORE the fragment stage divides x by w.
cbuffer PerCamera : register(b0)
{
    float4 time : packoffset(c0);
    float4 projection : packoffset(c5);
};
cbuffer PerDraw : register(b1) { float4x4 objectToWorld : packoffset(c0); };
cbuffer PerFrame : register(b2) { float4x4 worldToClip : packoffset(c17); };

struct Output {
    float4 position : SV_POSITION;
    float2 surface : TEXCOORD0;
    float2 phase : TEXCOORD2;
    float4 mask : TEXCOORD1;
};

Output main(float4 position : POSITION, float3 normal : NORMAL, float4 uv : TEXCOORD0)
{
    Output o;
    float4 clip = mul(worldToClip, mul(objectToWorld, float4(position.xyz,1)));
    o.position = clip;
    o.surface = uv.xy;
    o.phase = float2(0.1 * uv.y + 0.5 * cos(uv.y + time.x),
                     0.33 - 0.05 * uv.y + cos(4.0 + 0.33 * time.x));
    o.mask = float4(0.5 * (clip.xy * float2(1,projection.x) + clip.w), clip.zw);
    if (uv.w < -0.5)
        o.mask.xw = float2(0.5 * uv.z, -uv.w);
    return o;
}

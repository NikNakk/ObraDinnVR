// The game has already drawn the scene, edges and UI. Change only the
// coordinates used to sample its two one-bit threshold patterns.
Texture2D Scene : register(t0);
Texture2D Dither : register(t1);
SamplerState sceneSampler : register(s0);
SamplerState tileSampler : register(s1);
#ifdef DIFFUSION
Texture2D Diffusion : register(t2);
SamplerState diffusionSampler : register(s2);
Texture2D Depth : register(t3);
SamplerState depthSampler : register(s3);
#else
Texture2D Depth : register(t2);
SamplerState depthSampler : register(s2);
#endif

cbuffer WorldDots : register(b0)
{
    float4 rayOrigin : packoffset(c0); // ray at lower left, sky tile repeats per radian
    float4 across    : packoffset(c1); // horizontal delta, reversed Z coefficient
    float4 up      : packoffset(c3); // vertical delta, inverse far
    float4 eye       : packoffset(c4); // world position, surface tile repeats per metre
};

float2 planeUV(float3 p, float3 axis)
{
    if (axis.y >= max(axis.x,axis.z)) return p.xz;
    return axis.x > axis.z ? p.zy : p.xy;
}

float2 skyUV(float3 ray)
{
    // Six fixed faces avoid a pinched pole. Angular coordinates keep
    // the pattern near the same size across each face.
    float3 a = abs(ray);
    float2 s = planeUV(ray, a) / max(a.x,max(a.y,a.z));
    return s * (0.78539816 + 0.273 * (1.0 - abs(s))) * rayOrigin.w;
}

float2 worldUV(float2 uv)
{
    float3 ray = rayOrigin.xyz + uv.x * across.xyz + uv.y * up.xyz;
    float raw = Depth.SampleLevel(depthSampler,uv,0).r;
    float3 delta = ray / (up.w + raw * across.w);
    float3 axis = abs(cross(ddx(delta),ddy(delta)));
    // No geometry in the depth buffer means the sky layer.
    if (raw <= 0.0) return skyUV(ray);
    return planeUV(eye.xyz + delta, axis) * eye.w;
}

float4 main(float4 position : SV_POSITION, float2 uv : TEXCOORD0, float2 desktop : TEXCOORD5) : SV_Target
{
    float4 scene = Scene.Sample(sceneSampler,uv);
    uint flags = (uint)round(scene.a*255.0);
    float2 tile = desktop;
    if (rayOrigin.w > 0) tile = worldUV(uv);
    float2 pattern = Dither.SampleLevel(tileSampler,tile,0).rg;
    float ink = step((flags & 16) ? pattern.x : pattern.y,scene.r);
#ifdef DIFFUSION
    float diffused = Diffusion.Sample(diffusionSampler,uv).b;
    if (flags & 32) ink = diffused;
#endif
    float outline = scene.g * step(pattern.y,scene.b);
    ink = lerp(ink,(float)(flags & 1),outline);
    float invert = (float)((flags >> 1) & 1);
    float solid = (float)((flags >> 3) & 1);
    return float4(lerp(ink,1.0 - step(0.5,ink),invert),invert,outline,solid);
}

// WPF equivalent of the ZenithPC frosted window filter: a soft displacement
// followed by backdrop blur and the reference saturation/brightness lift.
// fxc /T ps_2_0 /E main /Fo FrostedBackdrop.ps FrostedBackdrop.hlsl
sampler2D backdrop : register(s0);
float2 radius : register(c0);

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 edge = min(uv, 1.0 - uv);
    float2 warp = sin(uv.yx * float2(20.0, 16.0) + uv * 7.0);
    uv += warp * radius * (0.24 + 0.34 * saturate(1.0 - edge * 7.0));

    float4 glass = tex2D(backdrop, saturate(uv)) * 0.28;
    glass += tex2D(backdrop, saturate(uv + radius * float2( 1,  0))) * 0.12;
    glass += tex2D(backdrop, saturate(uv + radius * float2(-1,  0))) * 0.12;
    glass += tex2D(backdrop, saturate(uv + radius * float2( 0,  1))) * 0.12;
    glass += tex2D(backdrop, saturate(uv + radius * float2( 0, -1))) * 0.12;
    glass += tex2D(backdrop, saturate(uv + radius * float2( 1,  1))) * 0.06;
    glass += tex2D(backdrop, saturate(uv + radius * float2(-1,  1))) * 0.06;
    glass += tex2D(backdrop, saturate(uv + radius * float2( 1, -1))) * 0.06;
    glass += tex2D(backdrop, saturate(uv + radius * float2(-1, -1))) * 0.06;
    float luma = dot(glass.rgb, float3(0.213, 0.715, 0.072));
    glass.rgb = min(glass.a, saturate(lerp(luma, glass.rgb, 1.22) * 1.04));
    return glass;
}

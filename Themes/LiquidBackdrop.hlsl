// Only the cropped backdrop of a lens is passed to this shader. Its content
// (icons and text) is drawn above it, outside the effect.
// fxc /T ps_2_0 /E main /O3 /Fo LiquidBackdrop.ps LiquidBackdrop.hlsl
sampler2D backdrop : register(s0);
float4 size  : register(c0); // width, height, depth/width, depth/height
float4 lens  : register(c1); // radius, 1/bevel, core half width and height in DIPs
float4 tint  : register(c2);
float4 light : register(c3); // light direction, tint luminance, 1/spotlight radius
float2 pointer : register(c4); // offset from the centre in units of spotlight radius

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    // Distance and normal of the rounded rectangle, including circular ends.
    float2 p = (uv - 0.5) * size.xy;
    float2 side = p - clamp(p, -lens.zw, lens.zw);
    float length2 = max(dot(side, side), 0.0001);
    float inverse = rsqrt(length2);
    float2 normal = side * inverse;
    float inset = lens.x - length2 * inverse;
    float edge = saturate(1.0 - inset * lens.y);

    // On a circular bevel, edge = sin(incident angle). Snell's law for a
    // perpendicular view ray entering glass (n = 1.5) gives its XY component.
    const float eta = 1.0 / 1.5;
    float cosI = sqrt(1.0 - edge * edge);
    float cosT = sqrt(1.0 - eta * eta * edge * edge);
    float2 bend = normal * size.zw * (edge * (cosT - eta * cosI));
    float3 scene = tex2D(backdrop, uv - bend).rgb;
    scene.r = tex2D(backdrop, uv - bend * 1.045).r;
    scene.b = tex2D(backdrop, uv - bend * 0.955).b;

    // Protect the foreground from bright patches on dark glass and vice versa.
    float luminance = dot(scene, float3(0.213, 0.715, 0.072));
    float density = saturate(tint.a + abs(luminance - light.z) * 0.32);
    float3 colour = lerp(scene, tint.rgb, density);

    float reflection = dot(normal, light.xy);
    float shine = reflection * reflection;
    float rim = saturate(1.65 - inset);
    // Darken just inside the bevel so the curve remains visible on pale scenes.
    colour *= 1.0 - 0.42 * (edge - edge * edge);
    float highlight = rim * (0.14 + 0.72 * shine) + edge * edge * (0.035 + 0.25 * shine);
    float2 delta = p * light.w - pointer;
    float spot = saturate(1.0 - dot(delta, delta));
    highlight += spot * (0.075 + edge * 0.42);
    colour = lerp(colour, 1.0, saturate(highlight));
    return float4(colour, 1.0) * saturate(inset + 0.5);
}

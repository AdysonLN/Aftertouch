// Run Compile.ps1 after editing. The compiled shaders are committed, so building needs no shader compiler.
cbuffer Frame : register(b0) {
    row_major float4x4 LocalToClip;   // from round the anchor to the overlay's own tile
    float4 SceneTexel;                // tile pixel to scene depth texel: offset, scale
    float4 SceneLimitAndUv;           // last texel of the scene depth; part of the tile in use
    float4 Style;                     // opacity, is there scene depth, 1 reversed depth / -1 forward, how steeply a band's ends fade (0: not a band)
    float4 Bias;                      // a small step toward the camera, in clip z and w
    float4 Tint;
    float4 Edge;                      // for a line: how wide it is in the tile, and half a pixel of that
}
cbuffer Bones : register(b1) { float4 Bone[768]; }   // three rows each
Texture2D<float4> Image : register(t0);
SamplerState Clamped : register(s0);

struct SkinIn {
    float3 RestA : POSITION0; uint4 BonesA0 : BLENDINDICES0; uint4 BonesA1 : BLENDINDICES1; float4 WeightsA0 : BLENDWEIGHT0; float4 WeightsA1 : BLENDWEIGHT1;
    float3 RestB : POSITION1; uint4 BonesB0 : BLENDINDICES2; uint4 BonesB1 : BLENDINDICES3; float4 WeightsB0 : BLENDWEIGHT2; float4 WeightsB1 : BLENDWEIGHT3;
    float2 CutOpacity : TEXCOORD0;
};
struct MeshOut { float4 Pos : SV_Position; float Opacity : TEXCOORD0; };

float3 Posed(float3 rest, uint4 b0, uint4 b1, float4 w0, float4 w1) {
    float4 at = float4(rest, 1);
    float3 sum = 0;
    [unroll] for (int i = 0; i < 4; i++) {
        uint a = b0[i] * 3, b = b1[i] * 3;
        sum += float3(dot(Bone[a], at), dot(Bone[a + 1], at), dot(Bone[a + 2], at)) * w0[i];
        sum += float3(dot(Bone[b], at), dot(Bone[b + 1], at), dot(Bone[b + 2], at)) * w1[i];
    }
    return sum;
}

MeshOut SkinVS(SkinIn v) {
    MeshOut o;
    float3 local = Posed(v.RestA, v.BonesA0, v.BonesA1, v.WeightsA0, v.WeightsA1);
    // only points made where a triangle was cut have a second end
    [branch] if (v.CutOpacity.x > 0)
        local = lerp(local, Posed(v.RestB, v.BonesB0, v.BonesB1, v.WeightsB0, v.WeightsB1), v.CutOpacity.x);
    o.Pos = mul(float4(local, 1), LocalToClip);
    o.Opacity = v.CutOpacity.y;
    return o;
}

// The furthest of the four texels round a place. On a face seen at a slant, and where two of them meet, the nearest one alone
// is in front of that very face as often as not: it had stripes and gaps.
float SceneAt(float2 at) {
    int2 last = int2(SceneLimitAndUv.xy), a = clamp(int2(floor(at - 0.5)), int2(0, 0), last), b = min(a + 1, last);
    float4 four = float4(Image.Load(int3(a, 0)).r, Image.Load(int3(b.x, a.y, 0)).r, Image.Load(int3(a.x, b.y, 0)).r, Image.Load(int3(b, 0)).r) * Style.z;
    return min(min(four.x, four.y), min(four.z, four.w)) * Style.z;
}

// How much of a place on the mesh is to be seen: 0 behind the scene.
float Seen(float4 pos) {
    float scene = SceneAt(SceneTexel.xy + pos.xy * SceneTexel.zw);
    // SV_Position.w is clip w itself, not 1/w. Compare in normalized depth, with room for touching the surface.
    float2 nearer = float2(pos.z, 1) + Bias.xy / pos.w;
    float tolerance = 0.0000001;
    if (nearer.y > 0.00001)
        tolerance = max(tolerance, (nearer.x / nearer.y - pos.z) * Style.z);
    // (the scene may have been drawn half a texel off, another way each frame: on a slant that's this much depth)
    float2 slant = abs(float2(ddx(pos.z), ddy(pos.z))) / SceneTexel.zw;
    float slack = min((slant.x + slant.y) * 0.5, tolerance * 4);
    return smoothstep(-tolerance, tolerance * 0.25, (pos.z - scene) * Style.z + slack);
}

float4 MeshPS(MeshOut i) : SV_Target {
    float visibility = 1;
    [branch] if (Style.y != 0) {
        visibility = Seen(i.Pos);
        if (visibility <= 0.001) discard;
    }
    // (a band's: how far along it)
    float opacity = Style.w > 0 ? smoothstep(0, 1, (1 - abs(i.Opacity)) * Style.w) : saturate(i.Opacity);
    return float4(Tint.rgb, opacity * Style.x * visibility);
}

// For a line: where the mesh is, and where it's seen. Two things: where something stands in front of it isn't its edge.
float4 ShapePS(MeshOut i) : SV_Target {
    float there = saturate(i.Opacity), visibility = 1;
    [branch] if (Style.y != 0) visibility = Seen(i.Pos);
    return float4(there, there * visibility, 0, 1);
}

struct ScreenOut { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; };
ScreenOut CompositeVS(uint id : SV_VertexID) {
    ScreenOut o;
    o.Uv = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Uv *= SceneLimitAndUv.zw;
    return o;
}
float4 CompositePS(ScreenOut i) : SV_Target { return Image.Sample(Clamped, i.Uv); }

// Is the mesh there, that way from a place. (Past the tile's end it goes on as it is there: what the screen cuts off has no edge there)
float There(float2 uv, float angle, float far) {
    float2 way;
    sincos(angle, way.x, way.y);
    return Image.SampleLevel(Clamped, clamp(uv + way * Edge.xy * far, Edge.zw, SceneLimitAndUv.zw - Edge.zw), 0).x;
}

// On the mesh's own pixels, as far from its edge as the line is wide.
float4 LinePS(ScreenOut i) : SV_Target {
    float seen = Image.SampleLevel(Clamped, i.Uv, 0).y;
    if (seen <= 0.001) discard;
    // (most of something big is deep inside it: eight places tell, as much further out as no edge nearer than the line is wide fits between two of them)
    float inside = 1;
    [unroll] for (int k = 0; k < 8; k++) inside = min(inside, There(i.Uv, k * 0.78539816, 1.09));
    if (inside > 0.999) discard;
    inside = 1;
    // (half as far too, for gaps smaller than the line)
    [unroll] for (int j = 0; j < 16; j++) inside = min(inside, min(There(i.Uv, j * 0.39269908, 1), There(i.Uv, j * 0.39269908, 0.5)));
    return float4(Tint.rgb, Style.x * seen * (1 - inside));
}

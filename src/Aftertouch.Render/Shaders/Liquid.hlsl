// A drink on its way down: see-through pieces of a stream, drops, and where it lands. Drawn by ScreenRenderer.
// Run Compile.ps1 after editing. The compiled shaders are kept beside it, so building needs no shader compiler.
cbuffer Frame : register(b0) {
    row_major float4x4 ViewProjection;
    float4 Anchor;      // xyz, w: time
    float4 Right, Up;
    float4 Depth;       // scene depth to distance: y / (depth - x); z: there is any
    float4 Screen;      // x: there is a picture; y: pixels high; zw: scene depth texels to a pixel
};
Texture2D<float> Noise : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> SceneSmall : register(t2);      // (the scene so far and every smaller size of it: made already, for the smoke's light)
SamplerState Smooth : register(s0);
float3 Picture(float2 uv, float level) { return SceneSmall.SampleLevel(Smooth, uv, level).rgb; }
float Bumps(float2 at) {                          // (soft noise, 0 to 1, eight of its cells to one)
    float2 x = at * 8, c = floor(x), f = x - c;
    f = f * f * (3 - 2 * f);
    return Noise.SampleLevel(Smooth, (c - 32 * floor(c / 32) + f + 1.5) / 34, 0);
}
// A drink on its way down, and where it lands: see-through, bending what's behind it, darker where there's more of it.
// Whoever includes this gives it:  float3 Picture(float2 uv, float level)  - the finished scene (level: how far blurred, a mip)
//                                  float  Bumps(float2 at)                 - any smooth noise, 0 to 1, repeating
#ifndef LIQUID_CORE
#define LIQUID_CORE

float WaterEdge(float inside, float pixels) { return saturate(inside * pixels + .5); }                    // (inside: 1 in the middle, 0 at the edge)

// Tint: the drink's colour, as its glass has it. What light it lets by: that hue, 35 mm of it. A thin stream of the same drink is
// paler than a full glass.
float3 Through(float3 behind, float3 tint, float thick, float cloud, float3 light) {
    float3 clear = max(tint / max(max(tint.r, max(tint.g, tint.b)), .05) * .94, .02);
    clear = lerp(clear, tint + .02, .30);
    float3 kept = pow(clear, thick / .035 * (1 + 1.4 * exp(-thick / .010)));                             // (a stream a little stronger than it'd be: at a game's distance a real one can't be seen)
    float milky = cloud * (1 - exp(-thick / .0022));
    return lerp(behind * kept, tint * light, milky);
}

// (a coloured stream has a little of its own colour whatever's behind it: blue in front of brown wood would be black)
float Body(float3 tint, float cloud) { float most = max(tint.r, max(tint.g, tint.b)), least = min(tint.r, min(tint.g, tint.b)); return max(cloud, .55 * saturate((most - least) / max(most, .05) - .1)); }
float3 Lamp(float3 around) { return around * .55 + .45; }

// One piece of the stream. x: across, -1 to 1 over a quad that's 1.4 times as wide as the stream. age: seconds since this bit left
// the lip. born: when that was. r: how thick it is here, half, metres; px: the same in pixels. side, along: one r to the side and
// one down the stream, in the picture's uv.
float4 StreamLook(float2 uv, float x, float age, float born, float r, float px, float2 side, float2 along, float3 tint, float cloud, float light, float speed) {
    // it isn't a pipe: a hand's never steady, and surface tension pinches it into beads the longer it falls
    float wave = 9.02 * .0036;                                                                           // (the pinch that grows fastest: 9 times the radius)
    float beat = born * speed / wave * 6.2832;
    float grow = .014 * exp(min(age * 15, 6));                                                           // (Rayleigh, for a stream 7 mm thick)
    float shake = (Bumps(float2(born * 3.1, .37)) - .5) * .34 * saturate(age * 9) + (Bumps(float2(born * 9.3, .81)) - .5) * .20 * saturate(age * 14);
    float pinch = sin(beat + 2.2 * shake) + .35 * sin(beat * 2.03 + 1.1);
    float wide = 1 + min(grow, 1.35) * pinch * .8 + shake;
    if (wide < .08) return float4(0, 0, 0, 0);
    float n = x * 1.4 / wide;
    if (abs(n) > 1.35) return float4(0, 0, 0, 0);
    float cover = WaterEdge(1 - abs(n), px * wide);
    n = clamp(n, -.999, .999);
    float up = sqrt(1 - n * n);
    float slope = min(grow, 1.35) * cos(beat + 2.2 * shake) * .8 + (Bumps(float2(born * 14, .13 + x * .06)) - .5) * .9;
    float thick = 2 * r * wide * up;
    // a rod of water's a strong lens: what's behind it is seen turned round
    float2 bend = side * (-n * (1.1 + 1.5 * up)) + along * (-slope * 1.3);
    float3 lamp = Picture(saturate(uv + side * n * 18 - float2(0, .16)), 5) * 1.35 + .05;
    float3 behind = Picture(saturate(uv + bend), 0);
    float3 colour = Through(behind, tint, thick, Body(tint, cloud), Lamp(Picture(uv, 6)) * light);
    // its edges mirror the room; a bright line runs down it, broken where it ripples
    float rim = .03 + .75 * pow(1 - up, 3);
    colour = lerp(colour, lamp * light, saturate(rim));
    float lit = saturate(1 - abs(n + .40 + slope * .22) / .20);
    float lit2 = saturate(1 - abs(n - .56 + slope * .15) / .10);
    colour += (lamp * .55 + .45) * light * (lit * lit * (.40 + .5 * Bumps(float2(born * 22, .5))) + .35 * lit2 * lit2);
    return float4(colour, cover);
}

// A drop: a ball of the same.
float4 DropLook(float2 uv, float2 q, float r, float px, float2 side, float2 up2, float3 tint, float cloud, float light) {
    float d = length(q);
    if (d > 1.3) return float4(0, 0, 0, 0);
    float cover = WaterEdge(1 - d, px);
    float2 n = q * (min(d, .999) / max(d, .0001));
    float up = sqrt(max(0, 1 - dot(n, n)));
    float2 bend = (side * n.x + up2 * n.y) * -(1.0 + 1.2 * up);
    float3 lamp = Picture(saturate(uv - float2(0, .16)), 5) * 1.35 + .05;
    float3 colour = Through(Picture(saturate(uv + bend), 0), tint, 2 * r * up, Body(tint, cloud), Lamp(Picture(uv, 6)) * light);
    colour = lerp(colour, lamp * light, .03 + .8 * pow(1 - up, 3));
    float lit = saturate(1 - length(n - float2(-.36, .42)) / .30);
    return float4(colour + (lamp * .5 + .5) * light * lit * lit, cover);
}

// Where it lands: rings running out over the drink, and the froth it makes. q: -1 to 1 across the surface.
float4 LandingLook(float2 uv, float2 q, float2 side, float2 ahead, float hard, float froth, float time, float3 tint, float light) {
    float d = length(q);
    float fade = saturate((1 - d) * 5);
    float ring = sin(d * 26 - time * 30) * exp(-d * 2.6) * hard + (Bumps(q * .9 + time * .35) - .5) * .9 * hard;
    float2 way = q / max(d, .02);
    float2 bend = (side * way.x + ahead * way.y) * ring * .10;
    float3 colour = Picture(saturate(uv + bend), 0);
    float3 lamp = Picture(saturate(uv - float2(0, .22)), 5) * 1.3 + .05;
    colour += lamp * light * saturate(ring - .30) * .75;
    // (bubbles: little rings, thickest round where it goes in)
    float2 cell = q * 7 + float2(sin(time * 1.7 + q.y * 3), cos(time * 1.3 + q.x * 3)) * .25;
    float2 id = floor(cell), f = cell - id - .5;
    float pick = frac(sin(dot(id, float2(12.9898, 78.233))) * 43758.5453);
    float big = .20 + .26 * pick;
    float e = length(f - float2(frac(pick * 7.1) - .5, frac(pick * 3.7) - .5) * .4) / big;
    float bubble = (saturate(1 - abs(e - .86) * 7) * .7 + saturate(1 - e) * .22) * step(pick, froth * exp(-d * 1.4) * 1.5);
    colour = lerp(colour, (tint * .35 + .65) * light, bubble * saturate(froth * 2) * .8);
    return float4(colour, fade);
}
#endif

// Kind 6, a piece of stream: At its upper end, Side its lower one off that, Size and Thick how thick at each, Age and Born packed.
// Kind 7, a drop: At, Size. Kind 8, where it lands: At, Size across, Thick how hard, Side.x how much froth.
struct Sprite { float3 At : POSITION0; float Size : TEXCOORD0; float4 Look : TEXCOORD1; float4 Tone : TEXCOORD2; };
//   as laid out now:  Look = thick, turn, picture, own;  Tone = stretch, light, kind, spare
//   kind: 6, 7 or 8, and in its fraction how milky it is, 0 to .4
//   a piece of stream: Look = thick, lower.x, lower.y, tint;  Tone = lower.z, age (whole ms) + how much longer the lower's fallen (fraction), kind, born
struct Out { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; float Far : TEXCOORD1; nointerpolation float Kind : TEXCOORD2; nointerpolation float3 Tint : TEXCOORD3;
             float4 Bit : TEXCOORD4; nointerpolation float4 Ways : TEXCOORD5; };   // (Bit: age, born, thick m, thick px. Ways: a radius to the side and one along, in the picture)
// (rounded, not a half added: past 2^23 that half isn't there to add, and it went up to the next colour)
float3 Tint(float packed) { uint c = (uint)round(packed); return float3(c >> 16 & 255, c >> 8 & 255, c & 255) / 255; }
float2 Onto(float4 p) { return p.xy / max(p.w, .01) * float2(.5, -.5) + .5; }

Out LiquidVS(Sprite p, uint id : SV_VertexID) {
    static const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(-1,1), float2(-1,1), float2(1,-1), float2(1,1) };
    float2 c = corners[id];
    float3 at = p.At + Anchor.xyz, ahead = normalize(cross(Right.xyz, Up.xyz));
    Out o;
    o.Kind = p.Tone.z; o.Tint = Tint(p.Look.w); o.Uv = c; o.Bit = 0; o.Ways = 0;
    float3 world, side, along;
    float r = p.Size;
    if (p.Tone.z < 6.5) {
        float3 down = float3(p.Look.y, p.Look.z, p.Tone.x);
        float low = c.y * .5 + .5;
        along = normalize(down + float3(0, -1e-5, 0));
        side = normalize(cross(along, ahead) + Right.xyz * 1e-4);
        r = lerp(p.Size, p.Look.x, low);
        world = at + down * lerp(-.06, 1.0, low) + side * (c.x * 1.4 * r);
        float age = floor(p.Tone.y) * .001, longer = frac(p.Tone.y);
        o.Bit = float4(age + longer * low, p.Tone.w - longer * low, r, 0);
    } else if (p.Tone.z < 7.5) { side = Right.xyz; along = Up.xyz; world = at + (side * c.x + along * c.y) * (1.4 * r); o.Bit.z = r; }
    else { side = float3(1, 0, 0); along = float3(0, 0, 1); world = at + (side * c.x + along * c.y) * r; o.Bit.xy = float2(p.Look.x, p.Look.y); }
    o.Pos = mul(float4(world, 1), ViewProjection);
    o.Far = o.Pos.w;
    float2 here = Onto(o.Pos);
    o.Ways = float4(Onto(mul(float4(world + side * r, 1), ViewProjection)) - here, Onto(mul(float4(world + along * r, 1), ViewProjection)) - here);
    o.Bit.w = length(o.Ways.xy * float2(Screen.y * 1.7778, Screen.y));
    return o;
}
float Behind(Out i, float soft) {
    if (Depth.z == 0) return 1;
    float gap = SceneDepth.Load(int3(i.Pos.xy * Screen.zw, 0)) - Depth.x;
    float scene = abs(gap) < 1e-9 ? 1e6 : Depth.y / gap;
    if (scene <= 0) scene = 1e6;
    return saturate((scene - i.Far) / soft + .5);
}
float4 LiquidPS(Out i) : SV_Target {
    uint w, h, n; SceneSmall.GetDimensions(0, w, h, n);
    float2 uv = i.Pos.xy / float2(w, h);
    float cloud = saturate(frac(i.Kind) / .4);                                                           // (how milky: with the kind, as its fraction)
    float4 v = i.Kind < 6.5 ? StreamLook(uv, i.Uv.x, i.Bit.x, i.Bit.y, i.Bit.z, i.Bit.w, i.Ways.xy, i.Ways.zw, i.Tint, cloud, 1, .45)
             : i.Kind < 7.5 ? DropLook(uv, i.Uv * 1.4, i.Bit.z, i.Bit.w, i.Ways.xy, i.Ways.zw, i.Tint, cloud, 1)
                            : LandingLook(uv, i.Uv, i.Ways.xy, i.Ways.zw, i.Bit.x, i.Bit.y, Anchor.w, i.Tint, 1);
    v.a *= Behind(i, .004);
    if (v.a < .01) discard;
    return saturate(v);
}

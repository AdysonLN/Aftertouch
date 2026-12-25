// Small effects: flat pictures turned to the camera, drawn in the order given. Soft where they meet something, hidden
// behind it, and smoke is as light as the picture round it - dim in the dark.
// Run Compile.ps1 after editing. The compiled shaders are committed, so building needs no shader compiler.
cbuffer Frame : register(b0) {
    row_major float4x4 ViewProjection;
    float4 Anchor;      // xyz, w: time
    float4 Right, Up;
    float4 Depth;       // scene depth to distance: y / (depth - x); z: there is any; w: how far smoke fades over, in sizes
    float4 Screen;      // x: there is a picture to take the light from; zw: scene depth texels to a pixel
};
Texture2D<float> Atlas : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> SceneSmall : register(t2);
SamplerState Smooth : register(s0);
struct Sprite { float3 At : POSITION0; float Size : TEXCOORD0; float4 Look : TEXCOORD1; float4 Tone : TEXCOORD2; };   // EffectSprite. Look: strength, turn, picture, own; Tone: stretch, light, kind, -
struct Out { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; nointerpolation float4 Look : TEXCOORD1; float Far : TEXCOORD2; nointerpolation float3 Light : TEXCOORD3; float Reach : TEXCOORD4; nointerpolation float Kind : TEXCOORD5; };
Out EffectVS(Sprite p, uint id : SV_VertexID) {
    static const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(-1,1), float2(-1,1), float2(1,-1), float2(1,1) };
    float2 c = corners[id], t = c * float2(1, p.Tone.x);
    float s, k; sincos(p.Look.y, s, k);
    t = float2(t.x * k - t.y * s, t.x * s + t.y * k) * p.Size;
    Out o;
    float3 world = p.At + Anchor.xyz + Right.xyz * t.x + Up.xyz * t.y;
    // (a flame stands up from its wick, whichever way it's seen from; blown over at its top)
    if (p.Tone.z > .5 && p.Tone.z < 1.5) {
        float3 side = normalize(cross(float3(0, 1, 0), cross(Right.xyz, Up.xyz)) + Right.xyz * .001);
        float high = c.y * .5 + .5;
        world = p.At + Anchor.xyz + (side * (c.x + p.Look.y * high * high * 2.2) + float3(0, 1, 0) * (high * 2.6 - .16)) * p.Size;
    }
    // (a pour: straight down from the lip, as long as it's fallen, turned to the camera about itself)
    if (p.Tone.z > 3.5 && p.Tone.z < 4.5) {
        float3 side = normalize(cross(float3(0, 1, 0), cross(Right.xyz, Up.xyz)) + Right.xyz * .001);
        world = p.At + Anchor.xyz + side * (c.x * p.Size) - float3(0, 1, 0) * (p.Look.y * (.5 - .5 * c.y));
    }
    // (a torch's: out of its nozzle the way that points, turned to the camera about itself)
    if (p.Tone.z > 5.5 && p.Tone.z < 6.5) {
        float ca, sa, ce, se; sincos(p.Look.y, sa, ca); sincos(p.Look.z, se, ce);
        float3 way = float3(ce * sa, se, ce * ca);
        float3 side = normalize(cross(way, cross(Right.xyz, Up.xyz)) + Right.xyz * .001);
        world = p.At + Anchor.xyz + side * (c.x * p.Size) + way * ((c.y * .5 + .5) * p.Tone.x);
    }
    o.Kind = p.Tone.z;
    o.Pos = mul(float4(world, 1), ViewProjection);
    o.Uv = c * float2(.5, -.5) + .5;
    o.Look = p.Look;
    o.Far = o.Pos.w;
    o.Reach = p.Size;
    // (the light round it: the picture there, far blurred)
    float4 mid = mul(float4(p.At + Anchor.xyz, 1), ViewProjection);
    float2 uv = saturate(mid.xy / max(mid.w, .01) * float2(.5, -.5) + .5);
    float3 around = 0;
    if (Screen.x > 0) {
        [unroll] for (int i = 0; i < 4; i++) around += SceneSmall.SampleLevel(Smooth, saturate(uv + (corners[i == 3 ? 5 : i]) * .09), 6).rgb * .25;
        float lum = dot(around, float3(.30, .59, .11));
        o.Light = lerp(lum.xxx, around, .35) * .75 + .16 + .34 * sqrt(lum);
    } else o.Light = .62;
    o.Light *= p.Tone.y;
    return o;
}
float Behind(Out i, float soft, float least) {
    if (Depth.z == 0) return 1;
    float gap = SceneDepth.Load(int3(i.Pos.xy * Screen.zw, 0)) - Depth.x;
    float scene = abs(gap) < 1e-9 ? 1e6 : Depth.y / gap;
    if (scene <= 0) scene = 1e6;
    return saturate((scene - i.Far) / max(soft, .0008) + least);
}
// A lighter's flame: blue where it starts, nearly nothing round the wick, white-gold above, orange at the tip.
float4 Flame(Out i) {
    float y = 1 - i.Uv.y, t = Anchor.w;
    float sway = (Atlas.SampleLevel(Smooth, float2(.10, .12) + float2(.05 * sin(t * 1.9 + i.Look.w), .13 * frac(t * .9) + y * .06), 3) - .35) * .55;
    float x = (i.Uv.x - .5) * 2 + (sway + .05 * sin(t * 13 - y * 5)) * y * y;
    float high = .86 + .07 * sin(t * 9.1 + i.Look.w) + .05 * sin(t * 21.7);
    float up = saturate(y / high);
    float wide = .47 * pow(saturate(up * 4.2), .55) * pow(saturate(1 - up), .72);
    float d = saturate(1 - abs(x) / max(wide, .001));
    float body = smoothstep(0, .45, d);
    float3 blue = float3(.22, .34, 1), gold = float3(1, .80, .42), white = float3(1, .97, .86), tip = float3(1, .55, .16);
    float rise = smoothstep(.10, .42, up);
    float3 colour = lerp(blue, lerp(gold, white, smoothstep(.25, .9, d)), rise);
    colour = lerp(colour, tip, smoothstep(.66, 1, up) * .8);
    float hollow = 1 - .72 * smoothstep(.25, .9, d) * (1 - smoothstep(.06, .30, up));   // (dark round the wick)
    float a = body * lerp(.42, .96, rise) * hollow * smoothstep(0, .03, y) * smoothstep(0, .035, 1 - up) * i.Look.x;
    return float4(colour, saturate(a) * Behind(i, .003, .6));
}
// A torch's flame, blown out hard: a white-hot cone at the nozzle, a long thin blue one round it, brighter at its edge, roaring.
float4 Jet(Out i) {
    float y = 1 - i.Uv.y, t = Anchor.w;
    float rush = Atlas.SampleLevel(Smooth, float2(.06 + .10 * i.Uv.x, .55 * abs(frac(y * .15 - t * 1.15 + i.Look.w * .13) * 2 - 1) + .05), 2) - .35;
    float x = (i.Uv.x - .5) * 2 + (rush * .20 + .035 * sin(t * 61 - y * 9)) * y * y;
    float beat = 1 + .030 * sin(t * 47 + i.Look.w) + .022 * sin(t * 89);
    float up = saturate(y / (.95 * beat) + rush * .10 * y);
    float wide = lerp(.40, .66, smoothstep(0, .20, up)) * pow(saturate(1 - up), .62);
    float d = abs(x) / max(wide, .001);
    float rim = smoothstep(.40, .80, d) * smoothstep(1, .84, d);
    float veil = (smoothstep(1, .50, d) * .46 + rim * .34) * (1 - .66 * up) * (1 + rush * .8);
    float along = saturate(y / (.40 * beat));
    float narrow = .34 * pow(saturate(1 - along), .70);
    float e = abs(x) / max(narrow, .001);
    float core = smoothstep(1, .45, e) * smoothstep(1, .80, along);
    float halo = saturate(1 - abs(x) / max(narrow + .26, .001)) * smoothstep(1.5, .4, y / (.40 * beat)) * .55;
    float3 colour = lerp(float3(.26, .58, 1), float3(.44, .40, 1), smoothstep(.30, 1, up));
    colour = lerp(colour, float3(.48, .80, 1), saturate(halo * 1.6));
    colour = lerp(colour, lerp(float3(.62, .90, 1), float3(1, 1, 1), smoothstep(.95, .35, e)), core);
    float a = max(max(veil, halo), core * .97) * smoothstep(0, .015, y) * i.Look.x;
    return float4(colour, saturate(a) * Behind(i, .003, .6));
}
// (rounded, not a half added: past 2^23 that half isn't there to add, and it went up to the next colour)
float3 Tint(float packed) { uint c = (uint)round(packed); return float3(c >> 16 & 255, c >> 8 & 255, c & 255) / 255; }
// A pour, the old way: one flat strip with streaks running down it, thinner the faster it falls, in pieces when it's far.
float4 Pour(Out i) {
    float down = i.Look.z + i.Uv.y * i.Look.y, s = (sqrt(down / 4.9 + .0013) - .036 - Anchor.w) * 6.2832;   // (when it left the lip)
    float x = (i.Uv.x - .5) * 2 + .10 * sin(s * 3 + 1) * saturate(down * 8);
    float wide = lerp(.92, .46, saturate(down / .28)) + (.07 * sin(s * 7) + .06 * sin(s * 13 + 2)) * saturate(down * 12);
    float whole = 1 - saturate((down - .45) / .95);
    wide *= smoothstep(0, .5, whole * 2.4 + sin(s * 5) * .6 + sin(s * 11 + 2) * .5);
    if (i.Look.z > .002) wide *= sqrt(saturate(i.Uv.y * i.Look.y / .02));   // (let go of: its end's round)
    float d = 1 - abs(x) / max(wide, .001);
    float a = smoothstep(0, .16, d) * smoothstep(0, .012, (1 - i.Uv.y) * i.Look.y + .004);
    float streak = .5 + .5 * sin(s * 9 + x * 4) * sin(s * 4 - x * 7);
    float3 colour = Tint(i.Look.w) * (.50 + .52 * streak + .30 * smoothstep(0, .7, d)) * saturate(i.Light * 1.25);
    float shine = smoothstep(.20, .02, abs(x / max(wide, .001) + .34)) * (.55 + .45 * streak);
    colour = lerp(colour, saturate(i.Light * 1.2), shine * .55);
    return float4(colour, saturate(a * .90 * i.Look.x * Behind(i, .004, .35)));
}
// A soap bubble: next to nothing in the middle, its rim, the colours of a thin skin that runs down it and swirls - pale where
// that's thick, none at all where it's nearly gone - and the light from up there in it twice, the second time upside down.
float4 Bubble(Out i, float pixel) {
    float s, k; sincos(i.Look.y, s, k);
    float2 q = (i.Uv - .5) * float2(2, -2), p = float2(q.x * k - q.y * s, q.x * s + q.y * k);   // (its own turn's only for how it's drawn out)
    float r2 = dot(q, q), t = Anchor.w;
    float edge = saturate((1 - r2) / max(pixel * 6, .001));
    float z = sqrt(saturate(1 - r2)), rim = 1 - z;
    float2 on = p * (.62 + .38 * r2) * .11 + float2(.125 + .02 * sin(t * .31 + i.Look.w), .125 + .02 * cos(t * .23 + i.Look.w * 1.7));
    float swirl = Atlas.SampleLevel(Smooth, on + .05 * Atlas.SampleLevel(Smooth, on.yx + .013 * t, 3).xx, 2) - .4;
    float skin = lerp(690, 330, smoothstep(-.9, .9, p.y)) * (1 - .62 * i.Look.z * i.Look.z) + swirl * 420;   // (nanometres)
    float way = 2 * 1.33 * max(skin, 0) * sqrt(1 - r2 * .565);
    float3 film = .5 - .5 * cos(way * 6.2832 / float3(640, 535, 450));
    float back = .045 + .90 * rim * rim * rim;                       // (how much of what's round it comes back off it: more, the flatter)
    float3 light = saturate(i.Light * 1.25);
    float3 colour = light * lerp(film * 1.45, 1, .22 + .30 * rim);
    float a = back * (.35 + .85 * dot(film, .3333)) + .20 * smoothstep(.50, .95, r2) * smoothstep(1, .97, r2);
    float2 up = p - float2(-.36, .46), low = p - float2(.30, -.44);
    float pane = smoothstep(.17, .10, abs(up.x + up.y * .35)) * smoothstep(.20, .12, abs(up.y - up.x * .25)), small = smoothstep(.13, .05, length(low * float2(1, 1.5)));
    float glint = saturate(pane * .80 + small * .40);
    colour = lerp(colour, saturate(light * 1.5), glint);
    a = max(a, glint * .72);
    a *= 1 + 2 * saturate(pixel * 14 - .25);                         // (a small one far off: only its rim's left of it, so more of that)
    return float4(saturate(colour), saturate(a) * edge * saturate(i.Look.x) * Behind(i, i.Reach, .5));
}
float4 EffectPS(Out i) : SV_Target {
    float pixel = length(float2(ddx(i.Uv.x), ddy(i.Uv.x)));   // (one, in the picture's own measure. Not in there: it isn't to be had behind an if)
    if (i.Kind > .5) {
        if (i.Kind > 6.5) { float4 f = Bubble(i, pixel); if (f.a < .004) discard; return f; }
        if (i.Kind < 1.5) { float4 f = Flame(i); if (f.a < .003) discard; return f; }
        if (i.Kind > 3.5 && i.Kind < 4.5) { float4 f = Pour(i); if (f.a < .01) discard; return f; }
        if (i.Kind > 5.5) { float4 f = Jet(i); if (f.a < .003) discard; return f; }
        float r = length(i.Uv - .5) * 2;
        if (i.Kind > 4.5) {
            float drop = smoothstep(1, .7, r) * saturate(i.Look.x * 1.6) * Behind(i, .002, .5);
            if (drop < .01) discard;
            float lit = smoothstep(.55, .1, length(i.Uv - float2(.36, .34)) * 2);
            return float4(lerp(Tint(i.Look.w) * saturate(i.Light * 1.2), saturate(i.Light * 1.2), .15 + .6 * lit), drop);
        }
        if (i.Kind < 2.5) {
            float glow = pow(saturate(1 - r), 2.4) * .55 * i.Look.x * Behind(i, i.Reach * .8, .25);
            if (glow < .003) discard;
            return float4(i.Look.w > .5 ? Tint(i.Look.w) : float3(1, .58, .22), saturate(glow));
        }
        float spark = smoothstep(1, .3, r) * Behind(i, .002, .5);
        if (spark < .01) discard;
        return float4(1, .88, .55, spark);
    }
    float2 tile = float2(fmod(i.Look.z, 4), floor(i.Look.z / 4));
    // (it churns: the picture pushed about by another of them, slowly turning over)
    float2 push = float2(Atlas.SampleLevel(Smooth, float2(.5, .8125) * .5 + .24 * i.Uv.yx + float2(.03 * sin(Anchor.w * .33 + i.Look.w), 0), 2),
                         Atlas.SampleLevel(Smooth, float2(.02, .02) + .23 * i.Uv + float2(0, .03 * cos(Anchor.w * .28 + i.Look.w * 2)), 2)) - .3;
    float2 uv = i.Look.z > 14.5 ? i.Uv : clamp(i.Uv + push * .10, .004, .996);
    float thick = Atlas.Sample(Smooth, (tile + clamp(uv, .01, .99)) * .25);
    thick = thick * (.45 + 1.15 * thick);   // (its folds)
    float2 edge = abs(i.Uv - .5) * 2;
    thick *= saturate((1 - max(edge.x, edge.y)) * 8);
    if (Depth.z != 0) {
        float z = SceneDepth.Load(int3(i.Pos.xy * Screen.zw, 0));
        float gap = z - Depth.x;
        float scene = abs(gap) < 1e-9 ? 1e6 : Depth.y / gap;
        if (scene <= 0) scene = 1e6;
        thick *= saturate((scene - i.Far) / max(Depth.w * i.Reach, .0015) + (i.Look.z > 14.5 ? 1 : .35));
    }
    thick *= saturate((i.Far - .06) / .20);   // (not a wall of it right at the camera)
    float a = saturate(1 - exp(-1.7 * thick * i.Look.x));
    if (a < .002) discard;
    return float4(saturate(i.Light * (.86 + .22 * thick)), a);
}

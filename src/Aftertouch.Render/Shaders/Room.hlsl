// What's seen from inside something: with your head under water, or in a room full of steam; how deep a pool looks that's none too deep. One triangle over
// the finished scene, before the game's own windows. ScreenRenderer.
// Run Compile.ps1 after editing.
cbuffer Room : register(b0) {
    row_major float4x4 Back;                       // (a place on the screen to a way from the camera)
    float4 Depth;                                  // (as Liquid.hlsl's)
    float2 Size, Texels;                           // (the screen; scene depth texels to a pixel)
    float4 AcrossX, AcrossY, AcrossZ;              // (the world, from the camera, to its own: x along, y across, z up)
    float4 Ahead;                                  // (which way the camera looks; metres to one of its own)
    float4 Shape;                                  // (water: half long, half wide, how round its corners, how square - 0: by the corners. A barrel of a room: how wide, half how long, how high its middle, its floor)
    float4 Level;                                  // (how high the water, its floor, how stirred, how deep it's to look)
    float4 Colour;                                 // (the water's, the steam's; how much of it)
    float4 Lamp;                                   // (light in it: what colour, how much)
    float4 Look;                                   // (seconds; which: 0 water, 1 a room; drops on the glass, 0 to 1; how much of the moving about is left out)
};
Texture2D<float> Noise : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> SceneSmall : register(t2);
SamplerState Smooth : register(s0);
float3 Picture(float2 uv, float level) { return SceneSmall.SampleLevel(Smooth, uv, level).rgb; }
float Bumps(float2 at) {                          // (soft noise, 0 to 1, eight of its cells to one)
    float2 x = at * 8, c = floor(x), f = x - c;
    f = f * f * (3 - 2 * f);
    return Noise.SampleLevel(Smooth, (c - 32 * floor(c / 32) + f + 1.5) / 34, 0);
}
float Far(float2 uv) {
    if (Depth.z == 0) return 1e3;
    float gap = SceneDepth.Load(int3(saturate(uv) * Size * Texels, 0)) - Depth.x;
    float scene = abs(gap) < 1e-9 ? 1e3 : Depth.y / gap;
    return scene <= 0 ? 1e3 : min(scene, 1e3);
}
float3 Way(float2 uv) { float4 h = mul(float4(uv.x * 2 - 1, 1 - uv.y * 2, .5, 1), Back); return normalize(h.xyz / h.w); }
// Whoever includes this gives it: Picture, Bumps, Far, Way - a pixel's way from the camera, one long
#ifndef ROOM_CORE
#define ROOM_CORE
float Grey(float3 c) { return dot(c, float3(.299, .587, .114)); }
float3 Own(float3 way) { return float3(dot(AcrossX.xyz, way), dot(AcrossY.xyz, way), dot(AcrossZ.xyz, way)); }

// how far outside the water's edge that is, seen from above. Under 0: in it
float Off(float2 p) {
    if (Shape.w > 0) { float2 q = abs(p) / Shape.x; return (pow(pow(q.x, Shape.w) + pow(q.y, Shape.w), 1 / Shape.w) - 1) * Shape.x; }
    float2 q = abs(p) - (Shape.xy - Shape.z);
    return length(max(q, float2(0, 0))) + min(max(q.x, q.y), 0) - Shape.z;
}
// how high the water stands there over its level: long slow ones, short ones on them
float Waves(float2 p, float t) {
    float s = Level.z;
    return (.0050 + .022 * s) * (sin(p.x * 1.9 + t * 1.31) + .7 * sin(p.y * 2.3 - t * 1.07 + 1) + .5 * sin((p.x + p.y) * 3.1 + t * 1.9 + 2)) + .006 * (1 + 2 * s) * (Bumps(p * .30 + float2(t * .021, -t * .016)) - .5);
}
float2 Slope(float2 p, float t) {
    float d = .03, h = Waves(p, t);
    return float2(Waves(p + float2(d, 0), t) - h, Waves(p + float2(0, d), t) - h) / d;
}
// light the waves gather into lines: on a floor, a wall
float Net(float2 p, float t) {
    float2 w = p + .11 * float2(Bumps(p * .31 + t * .016), Bumps(p.yx * .29 - t * .019));
    float a = 1 - abs(Bumps(w * .47 + float2(t * .017, t * .013)) * 2 - 1), b = 1 - abs(Bumps(w.yx * .56 - float2(t * .015, -t * .020)) * 2 - 1);
    return pow(saturate(a), 14) * .45 + pow(saturate(a * b), 7) * 1.7;
}
// what so much water leaves of a colour: red goes first. And what the water itself shows of its own
float3 Through(float3 c, float metres, float3 own, float3 light) {
    float3 last = exp(-metres * (1.05 - own * .95) * lerp(.18, .75, Colour.w));
    return c * last + own * light * (1 - exp(-metres * lerp(.10, .42, Colour.w)));
}

// ---- drops on the glass after it's been under, or in a room full of steam: each bends what's behind it, some run down
float3 Glass(float3 c, float2 uv, float aspect, float wet, float t) {
    float2 p = float2(uv.x * aspect, uv.y); float2 bend = float2(0, 0); float glint = 0;
    [unroll] for (int i = 0; i < 2; i++) {
        float many = i == 0 ? 6 : 13; float2 q = p * many + .7 * float2(Bumps(p * .35 + i), Bumps(p.yx * .31 + 3 + i)); float2 cell = floor(q);
        // (each column at its own pace, in fits and starts)
        float col = Bumps(float2(cell.x * .377 + i * 3.1, .3)); float run = i == 0 ? (t * (.10 + .30 * col) + .25 * sin(t * (.9 + col) + col * 20)) : 0;
        q.y -= run; cell = floor(q); float2 f = q - cell - .5; float a = Bumps(cell * .173 + 1.7), b = Bumps(cell.yx * .211 + 5.3), k = Bumps(cell * .119 + 9.1);
        float r = lerp(.07, .36, b * b) * smoothstep(1.14 - wet * .50, 1.30 - wet * .50, k + .22); float2 o = f - (float2(a, b) - .5) * .62;
        if (i == 0) o.y *= o.y < 0 ? .72 : 1.15;     // (a tail over it)
        float d = length(o) / max(r, 1e-4);
        if (d < 1 && r > .01) { bend = o / r * (1 - d * d) * .55; glint = pow(saturate(dot(normalize(float3(o / r, sqrt(max(1 - d * d, 0)))), normalize(float3(-.45, -.60, .66)))), 24) * (1 - d) * 1.6; }
    }
    float much = saturate(length(bend) * 9);
    return lerp(c, Picture(uv - bend * float2(1 / aspect, 1) * .085, 1.2) * 1.04 + glint * .35, much);
}

// ---- under water
float3 Under(float2 uv, float aspect, float3 eye, float3 d, float reach, float t) {
    float per = Ahead.w, calm = 1 - Look.w;
    float up = d.z > 1e-4 ? (Level.x - eye.z) / d.z : 1e4;                           // (how far to its surface that way)
    float2 wob = (float2(Bumps(uv * float2(aspect, 1) * .55 + float2(t * .031, t * .023)), Bumps(uv.yx * .60 - float2(t * .027, -t * .019))) - .5) * (.016 + .012 * Level.z) * calm;
    float3 own = Colour.rgb;
    // (how light it is down there: as light as what's round it, and as its lamps)
    float3 day = (Picture(float2(.5, .22), 7) + Picture(float2(.5, .75), 7) + Picture(float2(.15, .5), 7) + Picture(float2(.85, .5), 7)) * .25; float3 light = (.34 + .66 * day / max(Grey(day), .02)) * (Grey(day) * 1.15 + .03) + Lamp.rgb * Lamp.w * .55;
    float len = min(reach, up); float3 c;
    if (up < reach) {
        // its surface from below: straight up the room over it, bent; further off a mirror of the water
        float3 at = eye + d * up; float2 s = Slope(at.xy, t) * (.8 + .4 * calm); float3 n = normalize(float3(-s.x, -s.y, 1)); float k = dot(d, n);
        float window = smoothstep(.60, .74, k); float3 out_ = Picture(saturate(uv + wob * 1.6 + s * .055 * float2(1, -1)), 1 + 2.2 * (1 - window)) * 1.05;
        float3 mirror = own * light * (.42 + .42 * Bumps(at.xy * .55 + s * 2.2)) + light * own * Net(at.xy * 1.5, t * 1.4) * .28;
        c = lerp(mirror, out_, window) + light * (.65 * own + .35) * pow(saturate(1 - abs(k - .67) * 7), 2) * (.35 + .65 * Bumps(at.xy * 1.3 + t * .05));
    } else {
        c = Picture(saturate(uv + wob), .6);
        // (light lying on what's there, let through by the waves)
        float3 at = eye + d * reach; c *= 1 + .60 * Net(at.xy * .95 + at.z * .5, t * 1.2) * saturate(1 - len * per * .10);
    }
    c = Through(c, len * per, own, light);
    // shafts of it, from where the surface lets it in
    float beams = 0; float3 sun = float3(.32, .20, 0);
    [unroll] for (int i = 0; i < 5; i++) { float3 p = eye + d * min(len, 3.2 / per) * (i + .5) / 5; p.xy += sun.xy * (Level.x - p.z); beams += pow(saturate(Bumps(p.xy * .42 + float2(t * .017, -t * .012)) * 1.25 - .18), 5) * saturate(1.15 - (Level.x - p.z) * per * .55); }
    c += light * (own * .7 + .3) * beams * .085 * saturate(len * per * .8);
    // specks and small bubbles in it, going slowly up
    [unroll] for (int j = 0; j < 3; j++) {
        float dist = .35 + j * .38; if (dist > len * per) continue; float3 p = (eye + d * dist / per) * per; float2 q = float2(dot(p.xy, float2(.8, .6)) + p.x * .31, p.z - t * (.035 + .02 * j) * calm) * (9 - 1.6 * j); float2 cell = floor(q);
        float a = Bumps(cell * .271 + j), b = Bumps(cell.yx * .313 + 4 + j), k = Bumps(cell * .191 + 8.5); float2 o = q - cell - .5 - (float2(a, b) - .5) * .7; float r = .030 + .045 * b; float m = length(o) / r;
        if (k > .60 && m < 1) c += light * (.30 * smoothstep(1, .55, m) * smoothstep(.2, .85, m) + .5 * smoothstep(.35, 0, length(o / r + .35))) * (.9 - .22 * j);
    }
    // (closer in, the sides a little darker: a mask's edge)
    float2 e = (uv - .5) * float2(aspect, 1); return c * (1 - .28 * smoothstep(.35, 1.0, length(e)));
}

// ---- its surface, looked down on: the model of it is clear glass, there's nothing to see of that from above. metres: what a depth in the picture is that way
float Ripples(float2 m, float t) {                 // (metres: long soft ones, short ones across them)
    float2 q = float2(m.x * .82 + m.y * .57, m.y * .82 - m.x * .57);
    return Bumps(m * float2(.24, .40) + float2(t * .020, t * .034)) * .62 + Bumps(q * float2(.52, .36) + float2(-t * .040, t * .022)) * .34 + Bumps(m * 1.15 + float2(t * .060, -t * .052)) * .10;
}
float3 Above(float3 c, float2 uv, float aspect, float3 eye, float3 d, float in_, float metres, float t) {
    float per = Ahead.w, dist = in_ * per, calm = 1 - .7 * Look.w; float2 p = eye.xy + d.xy * in_, m = p * per; float fades = smoothstep(26, 9, dist);
    const float e = .035; float h = Ripples(m, t); float2 s = (float2(Ripples(m + float2(e, 0), t), Ripples(m + float2(0, e), t)) - h) / e * .22 * (1 + 1.3 * Level.z) * calm + Slope(p, t) * 1.2;
    // what's under it, bent. (Not what stands before it: that isn't in the water)
    float2 to = uv + s * float2(1 / aspect, 1) * .050 / max(dist, .8) * fades; if (Far(to) * metres < in_) to = uv; c = Picture(to, 0);
    float light = Grey(Picture(uv, 5)) * 1.15 + .035; float3 own = Colour.rgb; float3 pale = lerp(own, float3(1, 1, 1), .72) * light;
    // a little of its own colour over it, darker and lighter with the swell; light that gathers in lines; the sky in it
    float lean = dot(s, float2(.80, .60)); lean = lean / (1 + abs(lean) * 1.6);
    c = lerp(c, own * light * 1.15, .16); c *= 1 + lean * .62 * fades; c += pale * saturate(lean) * .24 * fades;
    c += pale * Net(m * .55 + s * .12, t * 1.3) * .22 * fades;
    float3 n = normalize(float3(-s * .80, 1)); float shine = pow(saturate(dot(n, normalize(normalize(float3(.30, .22, .93)) - d))), 700); c += (pale + Lamp.rgb * Lamp.w * .10) * shine * .60 * fades;
    // (where it meets its side)
    float side = -Off(p) * per; return c + pale * .30 * smoothstep(.045, .010, side) * fades;
}

// ---- the floor of a pool that looks deeper than it is: what's seen through where its floor lies
float3 Deeper(float2 uv, float3 eye, float3 d, float reach, float t, float3 floor_) {
    float per = Ahead.w, deep = -(Level.w - Level.x * per) / per; float in_ = (Level.x - eye.z) / min(d.z, -1e-4);
    float3 p = eye + d * max(in_, 0); float2 s = Slope(p.xy, t);
    // (bent as it goes in, by the waves too)
    float3 n = normalize(float3(-s.x * 1.6, -s.y * 1.6, 1)); float k = dot(d, n); float3 q = d / 1.33 + n * (-k / 1.33 - sqrt(max(1 - (1 - k * k) / 1.77, 0))); q = normalize(lerp(d, q, .55));
    // to its side, step by step, or to its floor
    float down = (p.z - deep) / max(-q.z, 1e-4), far = 0, flat_ = max(length(q.xy), 1e-4);
    [unroll] for (int i = 0; i < 12; i++) { float off = -Off(p.xy + q.xy * far); far += max(off, 0) / flat_; if (far > down) break; }
    bool wall = far < down; float len = min(far, down); float3 at = p + q * len; float3 own = Colour.rgb;
    // (how light it's meant to be: as light as its floor is where it really lies)
    float light = max(Grey(floor_) * 1.5, .02);
    float2 tile = wall ? float2(abs(at.x) * step(Shape.y * abs(at.x), Shape.x * abs(at.y)) + abs(at.y) * step(Shape.x * abs(at.y), Shape.y * abs(at.x)), at.z) : at.xy; tile *= per / .30; float2 g = abs(frac(tile) - .5); float line_ = smoothstep(.5 - .035, .5 - .012, max(g.x, g.y)) * saturate(1.6 - (in_ + len) * per * .11);
    float3 c = lerp(float3(.86, .93, .95), own, .28) * light * (wall ? .80 : 1) * (1 - .30 * line_) * (.93 + .07 * Bumps(floor(tile) * .37));
    float depth = (Level.x - at.z) * per; c *= 1 + (wall ? .5 : .95) * Net(at.xy * per * .42 + at.z * .3, t) * exp(-depth * .22);
    c += Lamp.rgb * Lamp.w * light * 1.3 * exp(-abs(at.z - Level.y) * per * .9) * (wall ? 1 : .4);
    c = Through(c, len * per, own, float3(light, light, light) * .75 + Lamp.rgb * Lamp.w * .25);
    // the light on its surface stays: what's brighter there than all round it
    float3 near = Picture(uv, 0) - Picture(uv, 3.5); return c + max(near, float3(0, 0, 0)) * 1.1;
}

// ---- a barrel with steam in it
float3 Steam(float3 c, float2 uv, float aspect, float3 eye, float3 d, float reach, float t) {
    float per = Ahead.w; float3 o = eye - float3(0, 0, Shape.z); float a = d.x * d.x + d.z * d.z, b = o.x * d.x + o.z * d.z, r = Shape.x, k = b * b - a * (dot(o.xz, o.xz) - r * r); if (k <= 0) return c;
    k = sqrt(k); float t0 = (-b - k) / max(a, 1e-6), t1 = (-b + k) / max(a, 1e-6); float e0 = (-Shape.y - eye.y) / (abs(d.y) < 1e-5 ? 1e-5 : d.y), e1 = (Shape.y - eye.y) / (abs(d.y) < 1e-5 ? 1e-5 : d.y);
    t0 = max(max(t0, min(e0, e1)), 0); t1 = min(min(t1, max(e0, e1)), reach); if (d.z < 0) t1 = min(t1, (Shape.w - eye.z) / d.z); if (t1 <= t0) return c;
    // (thicker under the roof, over the stones; it drifts)
    float sum = 0, step_ = (t1 - t0) / 7, calm = 1 - Look.w;
    [unroll] for (int i = 0; i < 7; i++) {
        float3 p = eye + d * (t0 + step_ * (i + .3 + .4 * Bumps(uv * 37.3))); float high = saturate((p.z - Shape.w) / (Shape.z + r - Shape.w));
        float puff = Bumps(float2(p.x * .33 + p.z * .11, p.y * .29 - p.z * .17) + float2(t * .013, t * .019) * calm) * .65 + Bumps(float2(p.x * .81 - p.y * .37, p.z * .85 - t * .045 * calm)) * .35;
        float2 s = float2(p.x, p.y - Level.x); sum += (.30 + 1.15 * high * high) * smoothstep(.22, .78, puff) * 1.7 + Level.y * exp(-dot(s, s) * 1.6) * smoothstep(Shape.w + .5, Shape.w + 1.1, p.z) * (.6 + puff);
    }
    float thick = 1 - exp(-sum * step_ * per * Colour.w * 1.15);
    // (as light as the room is, a little warm by the lamp; what's behind it goes soft)
    float3 soft = Picture(uv, min(4, 5 * thick)); float3 round = Picture(float2(.5, .45), 6) * .5 + Picture(uv, 5) * .5; float3 own = lerp(Colour.rgb * (Grey(round) * 1.25 + .06), round * 1.25 + .05, .35) + Lamp.rgb * Lamp.w * .10;
    return lerp(lerp(c, soft, saturate(thick * 1.4)), own, thick * .94);
}

float3 RoomLook(float2 uv, float aspect) {
    float t = Look.x; float3 way = Way(uv); float3 eye = float3(AcrossX.w, AcrossY.w, AcrossZ.w), d = Own(way); float reach = Far(uv) / max(dot(way, Ahead.xyz), .05);   // (its own metres are Ahead.w of ours: a way one of ours long is 1 / that of its own)
    float3 c = Picture(uv, 0);
    if (Look.y > .5) { c = Steam(c, uv, aspect, eye, d / max(length(d), 1e-6), reach * length(d), t); if (Look.z > .01) c = Glass(c, uv, aspect, Look.z, t); return c; }
    float far = reach * length(d); d = d / max(length(d), 1e-6);
    // the glass is a hand before the eye: some of it can be under and some not
    float3 lens = eye + d * (.11 / Ahead.w); float line_ = lens.z - Level.x - Waves(lens.xy, t); bool in_ = Off(lens.xy) < .02;
    if (in_ && line_ < 0) { c = Under(uv, aspect, eye, d, far, t); }
    else {
        if (Level.w > 0 && d.z < 0 && eye.z > Level.x) {
            float3 at = eye + d * far; float in2 = (Level.x - eye.z) / d.z; float3 p = eye + d * in2;
            if (in2 < far && Off(at.xy) < .06 && Off(p.xy) < 0) {
                // (its own floor, and the foot of its side: another's looked for further down. What's in the water before that: seen through so much of it)
                float low = smoothstep(Level.y + .16 / Ahead.w, Level.y + .05 / Ahead.w, at.z); float side = smoothstep(-.07, -.02, Off(at.xy)) * smoothstep(Level.x - .02, Level.x - .12, at.z);
                float3 day = Picture(uv, 4); float3 seen = Through(c, (far - in2) * Ahead.w * .8, Colour.rgb, float3(1, 1, 1) * Grey(day)); c = lerp(seen, Deeper(uv, eye, d, far, t, Picture(uv, 3)), max(low, side));
            }
        }
        if (d.z < -.02 && eye.z > Level.x) { float in3 = (Level.x - eye.z) / d.z; if (in3 < far + .02 / Ahead.w && Off(eye.xy + d.xy * in3) < 0) c = Above(c, uv, aspect, eye, d, in3, far / max(Far(uv), 1e-4), t); }
        if (Look.z > .01) c = Glass(c, uv, aspect, Look.z, t);
    }
    // where the water stands on the glass: a dark line, a bright one over it
    if (in_) { float w = abs(line_) * Ahead.w; c = lerp(c, c * .35 + Colour.rgb * .10, smoothstep(.0020, .0004, w) * .8); c += .10 * smoothstep(.0012, .0, abs(line_ * Ahead.w - .0024)); }
    return c;
}
#endif
void RoomVS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD0) { uv = float2(id == 1 ? 2 : 0, id == 2 ? 2 : 0); pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); }
float4 RoomPS(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target { return float4(saturate(RoomLook(uv, Size.x / Size.y)), 1); }

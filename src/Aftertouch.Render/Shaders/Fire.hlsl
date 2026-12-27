// Fireworks: every spark worked out here from when it was let go of - nothing's kept from frame to frame, and no two screens
// can get out of step. One draw for each burst or stream of sparks, one spark an instance. Light on light: no order to them.
// FireLight: their light on what stands round them, off the scene's depth.
// Run Compile.ps1 after editing. The compiled shaders are committed, so building needs no shader compiler.
cbuffer Frame : register(b0) {
    row_major float4x4 ViewProjection;
    float4 Anchor;      // xyz; w: time
    float4 Eye;         // the camera, round the anchor; w: a pixel's height, a metre off
    float4 Depth;       // scene depth to distance: y / (depth - x); z: there is any
    float4 Screen;      // xy: pixels; zw: scene depth texels to a pixel
    float4 RayX, RayY, RayZ;   // from a place on the screen (-1 to 1) to the way there, a metre deep
};
cbuffer Burst : register(b1) {
    float4 At;          // xyz round the anchor; w: seconds since it began
    float4 Axis;        // xyz: which way; w: what it is (FireKind)
    float4 Side;        // xyz: how fast what it comes off moves, or which way a shape's right is; w: its own number
    float4 First;       // rgb; w: how strong
    float4 Then;        // rgb; w: when they turn to that one, as a share of their life (over 1: never)
    float4 Flight;      // x: how fast they leave (a comet: how long it climbs); y: how much the air slows them; z: how hard they fall; w: how unlike each other they are (a comet: how high it goes)
    float4 Life;        // x: how long they last; y: how unlike in that; z: how long a tail, seconds; w: how thick, metres (half)
    float4 Shape;       // x: twinkling; y: how many there are at once; z: how wide a cone (cosine; -1: every way); w: when no more come (a stream)
    float4 Ends;        // x: a pop as they go out; y: tail's glitter; z: how much of a glow each has; w: how many points a shape has
};
cbuffer Form : register(b2) { float4 Points[64]; };   // a shape's: two each
Texture2D<float> SceneDepth : register(t0);

static const uint Segments = 6;
struct Out { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; float4 Tone : TEXCOORD1; float Far : TEXCOORD2; nointerpolation float Kind : TEXCOORD3; float Own : TEXCOORD4; };

float Hash(float n) { return frac(sin(n * 12.9898 + Side.w * 3.17) * 43758.5453); }
float3 Anyway(float a, float b) { float z = a * 2 - 1, r = sqrt(saturate(1 - z * z)), s, c; sincos(b * 6.2831853, s, c); return float3(r * c, z, r * s); }
float3 Across(float3 v) { return normalize(abs(v.y) < .95 ? cross(v, float3(0, 1, 0)) : cross(v, float3(1, 0, 0))); }

// Where something let go of with that speed is after so long: slowed by the air, falling.
float3 Flown(float3 v, float t) { float k = max(Flight.y, .02), e = (1 - exp(-k * t)) / k; return v * e - float3(0, 1, 0) * (Flight.z * (t - e) / k); }
// Where a comet is, so long after it left.
float3 Climbed(float t) { float u = saturate(t / Flight.x), left = 1 - u; return Axis.xyz * (Flight.w * (1 - left * left)) + Side.xyz * (sin(u * 9 + Side.w) * u * .35); }

// (where a spark was that long after it was let go of; a stream's: off what has moved on since)
float3 Been(float3 speed, float3 from, float then) { return At.xyz + from + Flown(speed, then); }

Out FireVS(uint id : SV_VertexID, uint spark : SV_InstanceID) {
    Out o = (Out)0;
    o.Pos = float4(0, 0, -2, 1);                       // (not to be seen)
    o.Kind = Axis.w;
    float n = spark + 1, age = At.w, life = Life.x * (1 + Life.y * (Hash(n * 1.7) * 2 - 1));
    o.Own = Hash(n * 2.3);
    bool stream = Axis.w > .5 && Axis.w < 2.5;
    float born = 0;
    float3 from = 0, speed;
    if (stream) {
        // (one place in the row after another: each comes round again once it's burnt out)
        float all = Shape.y, every = Life.x * (1 + Life.y) / all, turn = floor(age / every - spark * 1.0 - Hash(n * 5.1));
        float round_ = floor(turn / all);
        born = (spark + Hash(n * 5.1) + round_ * all) * every;
        n += round_ * 61.7;
        if (turn < 0 || born > Shape.w) return o;
        life = Life.x * (1 + Life.y * (Hash(n * 1.7) * 2 - 1));
        age -= born;
    }
    if (age < 0 || age > life) return o;
    float unlike = 1 + Flight.w * (Hash(n * 3.9) * 2 - 1);
    if (Axis.w < .5) speed = Anyway((spark + .5) / Shape.y, frac(spark * .61803399 + Hash(1.3)) + .04 * (o.Own - .5)) * Flight.x * unlike;   // (evenly all round)
    else if (Axis.w < 1.5) {
        // a stream: out of something, in a cone
        float c = lerp(1, Shape.z, pow(Hash(n * 7.3), Shape.z < -.5 ? 1 : 1.4)), s = sqrt(saturate(1 - c * c)), ts, tc; sincos(Hash(n * 9.1) * 6.2831853, ts, tc);
        float3 a = Across(Axis.xyz), b = cross(Axis.xyz, a);
        speed = (Axis.xyz * c + (a * tc + b * ts) * s) * Flight.x * unlike;
        from = -Side.xyz * age;                        // (it's moved on since)
    } else if (Axis.w < 2.5) {
        // a comet's: left behind on its way up
        from = Climbed(born);
        speed = Anyway(Hash(n * 7.3), Hash(n * 9.1)) * (.9 + 1.2 * Hash(n * 4.7)) - Axis.xyz * 1.6;
    } else {
        // a shape: each to its own place on it, a little off
        uint i = spark % (uint)Ends.w;
        float4 two = Points[i >> 1];
        float2 p = (i & 1) == 0 ? two.xy : two.zw;
        float3 up = cross(Axis.xyz, Side.xyz);
        speed = (Side.xyz * p.x + up * p.y) * Flight.x + Anyway(Hash(n * 7.3), Hash(n * 9.1)) * (Flight.x * Flight.w);
    }
    // ---- how bright it is by now, and what colour
    float t = age / life;
    float bright = First.w * smoothstep(0, .02, t) * (1 - smoothstep(.55, 1, t)) * (1 + 1.4 * exp(-t * 14));
    if (Shape.x > 0) bright *= lerp(1, step(.45, Hash(floor(Anchor.w * (9 + 5 * o.Own)) + n * 11.3)) * 1.8, Shape.x * smoothstep(.25, .45, t));
    float3 tint = lerp(First.rgb, Then.rgb, smoothstep(Then.w - .06, Then.w + .06, t));
    float wide = Life.w;
    // (goes out with a snap: a bright one, off to a side of it)
    float pop = 0;
    if (Ends.x > 0) { float since = (t - (.55 + .40 * Hash(n * 13.7))) * life; pop = Ends.x * step(0, since) * exp(-since * 16); if (since > .05) bright *= .0; }
    // ---- its head: a small soft light. Its tail: a ribbon along where it's been, turned to the camera
    float3 here = At.xyz + from + Flown(speed, age);
    if (id < 6) {
        static const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(-1,1), float2(-1,1), float2(1,-1), float2(1,1) };
        float2 c = corners[id];
        float4 mid = mul(float4(here + Anchor.xyz, 1), ViewProjection);
        if (mid.w < .012) return o;
        float pixel = mid.w * Eye.w, r = wide * Ends.z * (1 + pop * 1.5), shown = max(r, pixel * 1.6);
        float3 look = normalize(Eye.xyz - here), right = Across(look), up = cross(look, right);
        o.Pos = mul(float4(here + Anchor.xyz + (right * c.x + up * c.y) * shown, 1), ViewProjection);
        o.Uv = c;
        o.Tone = float4(lerp(tint, 1, saturate(pop)), (bright + pop * 2.2) * min(1, (r * r) / (shown * shown) * 1.6));
        o.Far = mid.w;
        o.Kind = -1;
        return o;
    }
    static const uint2 strip[6] = { uint2(0,0), uint2(1,0), uint2(0,1), uint2(0,1), uint2(1,0), uint2(1,1) };
    uint k = id - 6;
    uint2 q = strip[k % 6];
    float along = (k / 6 + q.x) / (float)Segments, side = q.y * 2.0 - 1;
    float back = min(age, Life.z * (.55 + .9 * Hash(n * 6.1))) * along, then = age - back;
    float3 was = Been(speed, from, then);
    float3 next = Been(speed, from, max(0, then - .02));
    float4 mid2 = mul(float4(was + Anchor.xyz, 1), ViewProjection);
    if (mid2.w < .012) return o;
    float pixel2 = mid2.w * Eye.w, thin = wide * (1 - .55 * along), drawn = max(thin, pixel2 * .75);
    float3 way = was - next, look2 = Eye.xyz - was;
    float3 off = cross(way, look2); off = dot(off, off) > 1e-14 ? normalize(off) : float3(0, 0, 0);
    o.Pos = mul(float4(was + Anchor.xyz + off * (drawn * side), 1), ViewProjection);
    o.Uv = float2(side, along);
    o.Tone = float4(tint, bright * (1 - along) * min(1, thin / drawn * 1.2));
    o.Far = mid2.w;
    return o;
}

float Behind(float4 pos, float far, float soft) {
    if (Depth.z == 0) return 1;
    float gap = SceneDepth.Load(int3(pos.xy * Screen.zw, 0)) - Depth.x;
    float scene = abs(gap) < 1e-9 ? 1e6 : Depth.y / gap;
    if (scene <= 0) scene = 1e6;
    return saturate((scene - far) / soft + 1);
}
float4 FirePS(Out i) : SV_Target {
    float bright = i.Tone.w, heart;
    if (i.Kind < 0) {
        // a head: a hard white middle, its colour round that
        float r2 = dot(i.Uv, i.Uv), r = sqrt(r2);
        if (r2 > 1) discard;
        float soft = (1 - r) * (1 - r);
        bright *= soft * .55 + exp(-r2 * 26) * 1.3;
        heart = exp(-r2 * 34);
    } else {
        float x = i.Uv.x * i.Uv.x;
        bright *= saturate(1 - x) * (1 - x * .5);
        heart = saturate(1 - x * 3) * (1 - i.Uv.y) * .45;
        // (a tail of embers: it glitters)
        if (Ends.y > 0) { float cell = floor(i.Uv.y * 14 + i.Own * 31); float g = frac(sin(cell * 91.7 + floor(Anchor.w * 18) * 7.3 + i.Own * 57) * 4375.5); bright *= lerp(1, step(.55, g) * 2.3, Ends.y); }
    }
    bright *= Behind(i.Pos, i.Far, min(.15, i.Far * .4));
    if (bright < .003) discard;
    float3 colour = lerp(i.Tone.rgb, 1, saturate(heart * min(1, i.Tone.w))) * bright;
    return float4(colour, 0);
}
// ---- a glow: a round light on the air, no spark to it. Drawn as one instance of six
Out FireGlowVS(uint id : SV_VertexID) {
    static const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(-1,1), float2(-1,1), float2(1,-1), float2(1,1) };
    Out o = (Out)0;
    float2 c = corners[id];
    float3 look = normalize(Eye.xyz - At.xyz), right = Across(look), up = cross(look, right);
    o.Pos = mul(float4(At.xyz + Anchor.xyz + (right * c.x + up * c.y) * Life.w, 1), ViewProjection);
    o.Uv = c;
    o.Tone = First;
    o.Far = o.Pos.w;
    return o;
}
float4 FireGlowPS(Out i) : SV_Target {
    float r = length(i.Uv);
    if (r > 1) discard;
    float a = pow(1 - r, 2.6) * i.Tone.w * Behind(i.Pos, i.Far, max(Life.w * .6, min(.05, i.Far * .3)));
    return float4(i.Tone.rgb * a, 0);
}

// ---- their light on what's there: as much more of the picture as that spot gets of it
cbuffer Lights : register(b3) { float4 LightAt[8]; float4 LightTint[8]; };   // At: xyz round the anchor, w: how far it goes. Tint: rgb, w: -
struct Whole { float4 Pos : SV_Position; float2 Ndc : TEXCOORD0; };
Whole FireLightVS(uint id : SV_VertexID) {
    Whole o;
    o.Ndc = float2(id == 1 ? 3 : -1, id == 2 ? 3 : -1);
    o.Pos = float4(o.Ndc, 0, 1);
    return o;
}
float Off(float2 pixel) {
    float gap = SceneDepth.Load(int3(pixel * Screen.zw, 0)) - Depth.x;
    float far = abs(gap) < 1e-9 ? 1e6 : Depth.y / gap;
    return far <= 0 ? 1e6 : far;
}
float3 Spot(float2 ndc, float far) { return Eye.xyz + (RayX.xyz * ndc.x + RayY.xyz * ndc.y + RayZ.xyz) * far; }
float4 FireLightPS(Whole i) : SV_Target {
    float2 step_ = float2(2, -2) / Screen.xy;
    float far = Off(i.Pos.xy);
    if (far > 400) discard;
    // (which way it faces: from the two beside it that lie nearer to it in depth)
    float l = Off(i.Pos.xy - float2(1, 0)), r = Off(i.Pos.xy + float2(1, 0)), u = Off(i.Pos.xy - float2(0, 1)), d = Off(i.Pos.xy + float2(0, 1));
    float3 here = Spot(i.Ndc, far);
    float3 x = abs(l - far) < abs(r - far) ? here - Spot(i.Ndc - float2(step_.x, 0), l) : Spot(i.Ndc + float2(step_.x, 0), r) - here;
    float3 y = abs(u - far) < abs(d - far) ? Spot(i.Ndc - float2(0, step_.y), u) - here : here - Spot(i.Ndc + float2(0, step_.y), d);
    float3 face = normalize(cross(x, y) + 1e-9);
    if (dot(face, Eye.xyz - here) < 0) face = -face;
    float3 sum = 0;
    [unroll] for (int k = 0; k < 8; k++) {
        float3 to = LightAt[k].xyz - here;
        float d2 = dot(to, to), reach = LightAt[k].w;
        float fall = saturate(1 - d2 / (reach * reach));
        sum += LightTint[k].rgb * (fall * fall * saturate(dot(face, to) / sqrt(d2 + .01) * .8 + .2));
    }
    return float4((1 - exp(-sum * 1.1)) * .72, 0);     // (never more than so much, however many there are)
}

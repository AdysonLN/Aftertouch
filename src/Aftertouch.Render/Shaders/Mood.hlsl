// The screen after a few drinks, or a joint: one triangle over the finished scene, before the game's own windows. ScreenRenderer.
// Run Compile.ps1 after editing.
cbuffer Mood : register(b0) {
    float Drunk, High, Time, Focus;                // (Focus: metres to whoever you're looking at - or yourself)
    float4 Depth;                                  // (as Liquid.hlsl's)
    float2 Size, Texels;                           // (the screen; scene depth texels to a pixel)
    float Shut, Had, Calm, Pad1;                   // (the lids; there's a picture from before; how much of the moving about is left out)
};
Texture2D<float> Noise : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> SceneSmall : register(t2);
Texture2D<float4> Last : register(t3);             // (half size: its trails are soft anyway)
SamplerState Smooth : register(s0);
float3 Picture(float2 uv, float level) { return SceneSmall.SampleLevel(Smooth, uv, level).rgb; }
float3 Before(float2 uv) { return Had > 0 ? Last.SampleLevel(Smooth, uv, 0).rgb : 0; }
float Bumps(float2 at) {                          // (soft noise, 0 to 1, eight of its cells to one)
    float2 x = at * 8, c = floor(x), f = x - c;
    f = f * f * (3 - 2 * f);
    return Noise.SampleLevel(Smooth, (c - 32 * floor(c / 32) + f + 1.5) / 34, 0);
}
float Far(float2 uv) {
    if (Depth.z == 0) return Focus;
    float gap = SceneDepth.Load(int3(saturate(uv) * Size * Texels, 0)) - Depth.x;
    float scene = abs(gap) < 1e-9 ? 1e3 : Depth.y / gap;
    return scene <= 0 ? 1e3 : min(scene, 1e3);
}
// What a few drinks, or a joint, do to your own screen. One pass over the finished scene, before the game draws its windows: names,
// chat and bars stay sharp and where they are.
// Whoever includes this gives it:  float3 Picture(float2 uv, float level), float3 Before(float2 uv) - the last picture this made,
//                                  float Far(float2 uv) - metres to what's there, float Bumps(float2 at) - smooth noise, 0 to 1, repeating
#ifndef MOOD_CORE
#define MOOD_CORE

// Where a pixel's picture comes from. Kept apart: the mouse has to be sent through the same.
float2 MoodWarp(float2 uv, float aspect, float drunk, float high, float time) {
    float2 c = (uv - .5) * float2(aspect, 1);
    float edge = saturate(length(c) * 1.25);
    // the room tips slowly, never by much, and is never let go past its own edges
    float roll = drunk * drunk * .020 * (sin(time * .41) + .5 * sin(time * .23 + 1.7));
    float close = 1 - (.066 * drunk * drunk + .030 * high) - .006 * drunk * sin(time * .37 + .6);
    float s = sin(roll), k = cos(roll);
    c = float2(c.x * k - c.y * s, c.x * s + c.y * k) * close;
    // swimming: broad and slow, least in the middle where you look and click
    float2 swim = float2(sin(c.y * 3.1 + time * .57) + .6 * sin(c.y * 6.7 - time * .43 + 2), cos(c.x * 2.7 + time * .49) + .6 * cos(c.x * 5.9 + time * .38 + 1));
    c += swim * (.0062 * drunk * drunk) * (.35 + .65 * edge);
    // breathing: walls and floor in and out, in cells that don't keep time with each other
    float2 cell = float2(sin(c.x * 9 + 1.3 * sin(c.y * 5 + time * .31)), sin(c.y * 10 + 1.3 * sin(c.x * 6 - time * .27)));
    c += cell * (.0040 * high * (.6 + .4 * sin(time * .7))) * (.30 + .70 * edge);
    return c / float2(aspect, 1) + .5;
}

float3 TurnHue(float3 c, float by) {
    // (round the grey line: as light as it was)
    float s = sin(by), k = cos(by);
    float l = dot(c, float3(.299, .587, .114));
    float i = dot(c, float3(.596, -.274, -.322)), q = dot(c, float3(.211, -.523, .312));
    float i2 = i * k - q * s, q2 = i * s + q * k;
    return max(0, float3(l + .956 * i2 + .621 * q2, l - .272 * i2 - .647 * q2, l - 1.106 * i2 + 1.703 * q2));
}
float3 Rainbow(float at) { return .5 + .5 * cos(6.2832 * (at + float3(0, .33, .67))); }

float3 MoodLook(float2 uv, float aspect, float drunk, float high, float focus, float time) {
    float2 at = MoodWarp(uv, aspect, drunk * (1 - Calm), high * (1 - Calm), time);
    float2 c = (uv - .5) * float2(aspect, 1);
    float edge = saturate(length(c) * 1.25);
    float far = Far(at);

    // --- drink: two of everything that isn't what you're looking at, drifting apart and together; soft away from there
    float apart = drunk * drunk * (.0085 + .0055 * sin(time * .33)) * (.07 + .93 * saturate(abs(1 / max(far, .3) - 1 / max(focus, .3)) * 4 - .12 + edge * edge * .25));
    float2 off = float2(cos(.35 * sin(time * .21)), .35 * sin(time * .27)) * (apart * (1 - Calm));
    float swimIn = .5 + .5 * sin(time * .29 + 2);
    float soft = drunk * (.4 + 2.3 * drunk * edge * edge + 1.3 * drunk * swimIn * saturate(abs(1 / max(far, .3) - 1 / max(focus, .3)) * 2.5));
    float split = high * .0028 * edge + drunk * .0010 * edge;                                           // (colours come apart toward the sides)
    float2 out2 = c / max(length(c), .001) / float2(aspect, 1) * split;
    float3 one = Picture(at + off, soft), two = Picture(at - off, soft + .3 * drunk);
    float both = .5 - .12 * (1 - drunk);
    float3 colour = lerp(one, two, both);
    // (of both pictures alike: red from the one and blue from the other had them come apart orange and blue, from a ring round the middle on)
    if (split > .0002) {
        colour.r = lerp(colour.r, lerp(Picture(at + off + out2, soft).r, Picture(at - off + out2, soft + .3 * drunk).r, both), .8);
        colour.b = lerp(colour.b, lerp(Picture(at + off - out2, soft).b, Picture(at - off - out2, soft + .3 * drunk).b, both), .8);
    }
    // lights bloom, warm
    float3 glow = Picture(at, 4.5);
    glow = max(0, glow - .28);
    colour += glow * lerp(float3(1, 1, 1), float3(1.15, .86, .60), drunk) * (.55 * drunk + .35 * high);
    float grey = dot(colour, float3(.299, .587, .114));
    colour = lerp(colour, lerp(float3(grey, grey, grey), colour, 1.12) * float3(1.05, 1.0, .92), drunk * .8);

    // --- smoke: colours drift through one another, edges carry a rainbow, what moves leaves a tail
    if (high > .001) {
        float field = Bumps(at * float2(aspect, 1) * .55 + float2(time * .013, -time * .009)) + .6 * Bumps(at * float2(aspect, 1) * 1.3 - time * .011);
        // (whoever you're looking at keeps most of their own colours: it's the room that goes)
        float room = .30 + .70 * saturate(abs(1 / max(far, .3) - 1 / max(focus, .3)) * 5 - .15);
        float turn = ((field - .8) * 4.4 + .8 * sin(time * .17)) * room;
        float3 rich = TurnHue(lerp(float3(grey, grey, grey), colour, 1 + .45 * high * room), turn * high);
        // (grey things take a little colour too: a wash of it, stronger in the dark)
        rich += (Rainbow(field * 1.15 + time * .025) - .5) * (.115 * high * room) * (1.25 - saturate(grey * 1.4));
        float2 px = float2(.0016, .0016 * aspect);
        float gx = dot(Picture(at + float2(px.x, 0), 1) - Picture(at - float2(px.x, 0), 1), float3(.33, .34, .33));
        float gy = dot(Picture(at + float2(0, px.y), 1) - Picture(at - float2(0, px.y), 1), float3(.33, .34, .33));
        float line2 = saturate(sqrt(gx * gx + gy * gy) * 2.6 - .10);
        rich += Rainbow(field * 1.7 + (at.x + at.y) * 1.2 - time * .06) * line2 * (.34 * high);
        // (far off and in the dark: a slow figure, folded, barely there)
        float a = atan2(c.y, c.x) + .25 * sin(time * .11), d = length(c);
        a = abs(frac(a / 1.0472 + .5) - .5) * 1.0472;
        float2 fold = float2(cos(a), sin(a)) * d;
        float figure = sin(fold.x * 24 - time * .9 + 2.4 * sin(fold.y * 17 + time * .5)) * sin(fold.y * 30 + 1.5 * sin(fold.x * 13 - time * .4));
        rich += Rainbow(d * 1.4 - time * .05 + figure * .12) * saturate(figure - .15) * (.20 * high * high) * saturate((far - 3) * .35) * (1 - saturate(grey * 1.6));
        colour = lerp(colour, rich, saturate(high * 1.4));
        float3 tail = TurnHue(Before(.5 + (uv - .5) * .996), .22) * (.972 - .05 * (1 - high));
        colour = lerp(colour, max(colour, tail), .80 * high * (1 - Calm));
    }
    // the corners close in
    float dark = 1 - saturate((length(c) - .42) * 1.25) * (.62 * drunk + .22 * high);
    return colour * dark;
}

// Heavy lids: a soft dark edge from above and below. shut: 0 open to 1.
float Lids(float2 uv, float shut) { float y = abs(uv.y - .5) * 2; return 1 - .92 * smoothstep(1.02 - shut * 1.0, 1.22 - shut * .72, y + .10 * (uv.x - .5) * (uv.x - .5) * 4); }
#endif
void MoodVS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD0) { uv = float2(id == 1 ? 2 : 0, id == 2 ? 2 : 0); pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); }
float4 MoodPS(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    return float4(saturate(MoodLook(uv, Size.x / Size.y, Drunk, High, Focus, Time) * Lids(uv, Shut)), 1);
}

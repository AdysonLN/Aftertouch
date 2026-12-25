// The screen after a few drinks, or a joint: one triangle over the finished scene, before the game's own windows. ScreenRenderer.
// Run Compile.ps1 after editing.
cbuffer Mood : register(b0) {
    float Drunk, High, Time, Focus;                // (Focus: metres to whoever you're looking at - or yourself)
    float4 Depth;                                  // (as Liquid.hlsl's)
    float2 Size, Texels;                           // (the screen; scene depth texels to a pixel)
    float Shut, Had, Calm, Blur;                   // (the lids; there's a picture from before; how much of the moving about is left out; going under: how soft)
    float Dark, Pad1, Pad2, Pad3;                  // (...and how dark)
    float2 Eyes; float Dart, Smear;                // (caffeine: where the eyes have run off to, how much they do that, how far they've still to go)
    float Sharp, Scrawl, Rays, Twitch;             // (all of it too sharp; outlines drawn over and over; the sides run in; a lid that jumps)
    float Ring, Thump; float2 Quake;              // (a heartbeat's wave: how far out it is, how much of one; all of it a pixel or two off)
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
    return c / float2(aspect, 1) + .5 + Quake;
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

// Too much coffee: each of these by itself, or all together. Nothing here makes the whole picture lighter and darker.
float Dice(float2 at) { return frac(sin(dot(at, float2(12.9898, 78.233))) * 43758.547); }
float3 Caffeine(float3 colour, float2 uv, float aspect, float time) {
    float2 wide = float2(aspect, 1), c = (uv - .5) * wide, at = MoodWarp(uv, aspect, Drunk * (1 - Calm), High * (1 - Calm), time);
    float from = length(c);
    float3 weigh = float3(.299, .587, .114);

    // --- too sharp: every edge harder than it is, the light a little colder
    if (Sharp > .002) {
        float3 fine = Picture(at, 0), near = Picture(at, 1.3), broad = Picture(at, 3);
        colour += clamp((fine - near) * 1.7 + (near - broad) * .35, -.15, .15) * Sharp;
        float g = dot(colour, weigh);
        colour = lerp(colour, (colour + (colour - g) * .10 + (g - .35) * .16) * float3(.93, 1.0, 1.08), Sharp);
    }

    // --- restless eyes: only where they are is it sharp, and they're never there for long
    if (Dart > .002) {
        float off = length((uv - Eyes) * wide), out2 = smoothstep(.17, .66, off) * Dart;
        colour = lerp(colour, Picture(at, 1 + 1.8 * out2), saturate(out2 * 1.5) * .85);
        // (on their way over: a short smear along it)
        if (Smear > .02) {
            float2 way = (Eyes - .5) * (Smear * .030);
            colour = lerp(colour, (Picture(at - way, 1) + Picture(at, 1) + Picture(at + way, 1)) / 3, .6 * Dart * Smear);
        }
        colour *= 1 - .10 * out2;
        colour += clamp((Picture(at, 0) - Picture(at, 1.6)) * 1.1, -.12, .12) * ((1 - smoothstep(.05, .32, off)) * Dart);
    }

    // --- a heartbeat goes out through the picture: a wave from the middle, a hand's breadth wide, gone at the sides
    if (Thump > .002) {
        float d = (from - Ring) / .080, wave = exp(-d * d) * smoothstep(.10, .30, from) * Thump;
        float2 pull = c / max(from, .001) / wide * wave;
        float3 moved = Picture(at - pull * .018, .3);
        colour = lerp(colour, moved + (moved - Picture(at + pull * .012, 1.4)) * .7, saturate(wave * 1.6));
        colour *= 1 - .09 * Thump * (1 - saturate(Ring * 1.1)) * smoothstep(.45, 1.0, from);      // (the sides a tenth darker with it, no more)
    }

    // --- what's at the sides runs in: thin streaks, each in its own time
    if (Rays > .002) {
        float round = atan2(c.y, c.x) * 25.465, much = 0;                                          // (a hundred and sixty ways round)
        [loop] for (int k = 0; k < 2; k++) {
            float way = floor(round + k * .5), n = time * (.85 + .5 * Dice(float2(way, 3.1 + k))) + Dice(float2(way, 7.7 + k)) * 9, life = frac(n);
            float some = step(.55, Dice(float2(way, floor(n) + 11.3 * k))), side = 1 - abs(frac(round + k * .5) * 2 - 1);
            float head = lerp(1.10, .44, life * life);
            float along = smoothstep(head, head + .05, from) * (1 - smoothstep(head + .10, head + .38, from));
            much += some * along * smoothstep(.35, .95, side * (.55 + .8 * saturate((from - head) * 2.2))) * sin(life * 3.14159);
        }
        // (light on dark, dark on light: seen by day too)
        colour = lerp(colour, lerp(float3(.93, .97, 1), float3(.10, .12, .16), smoothstep(.42, .62, dot(colour, weigh))), saturate(much) * .46 * Rays);
    }

    // --- outlines, drawn over and over by a hand that shakes: twice, and seven times a second somewhere else. Far off, hardly
    if (Scrawl > .002) {
        float turn = floor(time * 7 * (1 - Calm)), ink = 0, g = dot(colour, weigh);
        [loop] for (int i = 0; i < 2; i++) {
            float2 seed = float2(Dice(float2(turn, 1.7 + i)), Dice(float2(turn, 5.3 + i))) * 31;
            float2 q = at + (float2(Bumps(c * .62 + seed), Bumps(c * .62 + seed.yx + 13)) - .5) * (.024 * (.5 + .5 * Scrawl)) / wide;
            float2 px = float2(1, aspect) * (.95 / 720 / aspect);
            float gx = dot(Picture(q + float2(px.x, 0), 1) - Picture(q - float2(px.x, 0), 1), weigh), gy = dot(Picture(q + float2(0, px.y), 1) - Picture(q - float2(0, px.y), 1), weigh);
            // (a pen that skips)
            ink = max(ink, smoothstep(.05, .14, sqrt(gx * gx + gy * gy) / (.22 + .9 * dot(Picture(q, 2.5), weigh))) * smoothstep(.22, .45, Bumps(c * 1.9 + seed * .7)));
        }
        ink *= lerp(1, .35, smoothstep(4, 13, Far(at)));
        // (in the dark: chalk)
        colour = lerp(colour, lerp(float3(.88, .93, 1), float3(.03, .04, .07), smoothstep(.09, .20, g)), ink * lerp(.45, .80, smoothstep(.09, .22, g)) * Scrawl);
    }

    // --- a lid that jumps by itself: the outer corner of the one eye
    if (Twitch > .002) colour *= 1 - .82 * smoothstep(-.055, .020, .20 * Twitch * smoothstep(.20, .90, uv.x) - uv.y) * smoothstep(.15, .60, uv.x) * saturate(Twitch * 3);
    return colour;
}

// Heavy lids: a soft dark edge from above and below. shut: 0 open to 1.
float Lids(float2 uv, float shut) { float y = abs(uv.y - .5) * 2; return 1 - .92 * smoothstep(1.02 - shut * 1.0, 1.22 - shut * .72, y + .10 * (uv.x - .5) * (uv.x - .5) * 4); }

// Going under: soft all over, two of everything, then dark from the sides in, till only the lights are left. blur, dark: 0 to 1.
// Twelve looks round a spiral, in a picture that's small already: as soft as it likes for the same price, and no squares in it.
float3 Faint(float3 colour, float2 uv, float aspect, float blur, float dark, float time) {
    float2 c = (uv - .5) * float2(aspect, 1);
    if (blur > .003) {
        float wide = blur * blur * .034 + blur * .004;
        float level = clamp(log2(max(wide * Size.y * .85, 1)), 0, 6);
        float2 sway = float2(sin(time * .53), sin(time * .41 + 1)) * (.012 * blur * (1 - Calm));
        float2 apart = float2(.013 + .007 * sin(time * .37), .004 * sin(time * .29)) * (blur * blur * (1 - Calm));
        float3 sum = 0; float all = 0;
        [loop] for (int i = 0; i < 12; i++) {
            float r = sqrt((i + .5) / 12), a = i * 2.39996 + .6;
            float2 at = uv + sway + float2(cos(a), sin(a)) * (r * wide) / float2(aspect, 1) + ((i & 1) == 0 ? apart : -apart);
            float3 one = Picture(at, level);
            // (what's bright stays longest: lamps grow into soft discs)
            float w = (1 - .45 * r) * (1 + 2.5 * blur * smoothstep(.45, .95, dot(one, float3(.299, .587, .114))));
            sum += one * w; all += w;
        }
        sum /= all;
        float grey = dot(sum, float3(.299, .587, .114));
        sum = lerp(sum, float3(grey, grey, grey), .45 * blur) + max(0, sum - .5) * (1.2 * blur);
        colour = lerp(colour, sum, smoothstep(0, .35, blur));
    }
    // (a hole that closes: never quite round, never quite still)
    float edge = length(c * float2(.80, 1)) + .020 * sin(atan2(c.y, c.x) * 3 + time * .6);
    float hole = 1 - smoothstep(lerp(.95, .02, dark), lerp(1.55, .42, dark), edge);
    return colour * lerp(1, hole, saturate(dark * 2.2)) * (1 - .90 * dark * dark);
}
#endif
void MoodVS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD0) { uv = float2(id == 1 ? 2 : 0, id == 2 ? 2 : 0); pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); }
float4 MoodPS(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    float aspect = Size.x / Size.y;
    float3 colour = MoodLook(uv, aspect, Drunk, High, Focus, Time);
    if (Sharp + Dart + Thump + Rays + Scrawl + Twitch > .003) colour = Caffeine(colour, uv, aspect, Time);
    if (Blur + Dark > .003) colour = Faint(colour, uv, aspect, Blur, Dark, Time);
    return float4(saturate(colour * Lids(uv, Shut)), 1);
}

using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Aftertouch.Render;

/// <summary>What a sprite is drawn as.</summary>
public enum EffectKind {
    /// <summary>A puff from the atlas, as light as the picture round it. It churns slowly.</summary>
    Smoke,
    /// <summary>A small flame that stands up from its wick, whichever way it's seen from.</summary>
    Flame,
    /// <summary>A flame's warm light on the air round it, or an ember.</summary>
    Glow,
    /// <summary>A spark.</summary>
    Spark,
    /// <summary>A thin stream of liquid, straight down.</summary>
    Pour,
    /// <summary>A drop of it.</summary>
    Drop,
    /// <summary>A torch's flame, blown out of a nozzle: any way.</summary>
    Jet,
    /// <summary>A soap bubble.</summary>
    Bubble,
}

/// <summary>One flat picture of an effect, turned to the camera.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct EffectSprite {
    /// <summary>Where, round the frame's anchor. A flame's: its wick. A pour's: its upper end. A jet's: its nozzle.</summary>
    public Vector3 At;
    /// <summary>Half its width, in metres.</summary>
    public float Size;
    /// <summary>How thick or strong it is: 1 is usual, 0 nothing.</summary>
    public float Strength;
    /// <summary>Smoke, a bubble: its turn, in radians. A flame: how far it's blown over sideways. A pour: its length, in metres. A jet: <see cref="Aim"/>.</summary>
    public float Turn;
    /// <summary>Smoke: which of the atlas' 16 pictures. A pour: how far its upper end has fallen already, in metres. A jet: <see cref="Aim"/>. A bubble: how thin its skin's got, 0 to 1.</summary>
    public float Picture;
    /// <summary>Smoke, flames and bubbles: any number of its own, so that no two move alike. Pours and drops: <see cref="Colour"/>. A glow: that too, or 0 for a flame's.</summary>
    public float Own;
    /// <summary>How many times higher than wide. 1: as wide as high. A jet: its length, in metres.</summary>
    public float Stretch;
    /// <summary>How light it is, against what's round it: 1 is usual.</summary>
    public float Light;
    private float kind, spare;

    /// <summary>What it's drawn as.</summary>
    public EffectKind Kind {
        readonly get => (EffectKind)kind;
        set => kind = (float)value;
    }

    /// <summary>Which way a jet goes, for <see cref="Turn"/> and <see cref="Picture"/>.</summary>
    public static (float Turn, float Picture) Aim(Vector3 way) => (MathF.Atan2(way.X, way.Z), MathF.Asin(Math.Clamp(way.Y / MathF.Max(way.Length(), 1e-6f), -1f, 1f)));

    /// <summary>A pour's, drop's or glow's colour (0 to 1 each, as on the screen), for <see cref="Own"/>.</summary>
    public static float Colour(Vector3 rgb) {
        var c = Vector3.Clamp(rgb, Vector3.Zero, Vector3.One) * 255f;
        return ((int)(c.X + 0.5f) << 16) + ((int)(c.Y + 0.5f) << 8) + (int)(c.Z + 0.5f);   // (24 bits: exact in a float)
    }
}

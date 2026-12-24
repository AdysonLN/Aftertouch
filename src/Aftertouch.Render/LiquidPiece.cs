using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Aftertouch.Render;

/// <summary>A bit of a liquid on its way down: a length of its stream, a drop, or where it lands. Make them with
/// <see cref="Stream"/>, <see cref="Drop"/> and <see cref="Landing"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LiquidPiece {
    private Vector3 at;
    private float size;
    private Vector4 look, tone;

    private const float StreamKind = 6, DropKind = 7, LandingKind = 8;
    // (how milky it is goes with the kind, as its fraction: 0 to .4)
    private static float Kind(float kind, float cloud) => kind + 0.4f * Math.Clamp(cloud, 0f, 1f);

    /// <summary>A length of a stream, from one bit of it to the next below. A whole stream is a chain of them: each one's lower
    /// end is the next one's upper.</summary>
    /// <param name="upper">Its upper end, round the frame's anchor.</param>
    /// <param name="lower">Its lower one.</param>
    /// <param name="upperRadius">Half as thick as it is there, in metres.</param>
    /// <param name="lowerRadius">...and at the lower end.</param>
    /// <param name="upperAge">How long since the upper end left the lip, in seconds: the longer, the more it beads.</param>
    /// <param name="lowerAge">...and the lower one: longer ago, by less than a second.</param>
    /// <param name="born">When the upper end left the lip, in seconds from any start. The ripples go by this, so they fall with it.</param>
    /// <param name="colour">0 to 1 each, as on the screen.</param>
    /// <param name="cloud">0 clear, as water or whiskey is; 1 as white all through as milk.</param>
    public static LiquidPiece Stream(Vector3 upper, Vector3 lower, float upperRadius, float lowerRadius, float upperAge, float lowerAge, float born, Vector3 colour, float cloud = 0f) {
        var down = lower - upper;
        // (both ages in one number: whole milliseconds, and how much longer the lower one's fallen after the point)
        var ages = MathF.Round(MathF.Max(0f, upperAge) * 1000f) + Math.Clamp(lowerAge - upperAge, 0f, 0.99f);
        return new() { at = upper, size = upperRadius, look = new(lowerRadius, down.X, down.Y, EffectSprite.Colour(colour)), tone = new(down.Z, ages, Kind(StreamKind, cloud), born) };
    }

    /// <summary>A drop.</summary>
    public static LiquidPiece Drop(Vector3 at, float radius, Vector3 colour, float cloud = 0f) =>
        new() { at = at, size = radius, look = new(0f, 0f, 0f, EffectSprite.Colour(colour)), tone = new(0f, 0f, Kind(DropKind, cloud), 0f) };

    /// <summary>The level surface it lands on: rings running out from there, and froth.</summary>
    /// <param name="at">Where it lands, round the frame's anchor. A hair above the surface.</param>
    /// <param name="radius">How far out the rings go, in metres.</param>
    /// <param name="strength">How strong they are: 1 is a lot.</param>
    /// <param name="froth">How much it froths, 0 to 1.</param>
    /// <param name="colour">0 to 1 each, as on the screen.</param>
    /// <param name="cloud">0 clear, 1 as white all through as milk.</param>
    public static LiquidPiece Landing(Vector3 at, float radius, float strength, float froth, Vector3 colour, float cloud = 0f) =>
        new() { at = at, size = radius, look = new(strength, froth, 0f, EffectSprite.Colour(colour)), tone = new(0f, 0f, Kind(LandingKind, cloud), 0f) };
}

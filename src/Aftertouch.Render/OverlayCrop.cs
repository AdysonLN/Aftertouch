using System;
using System.Numerics;

namespace Aftertouch.Render;

/// <summary>The part of the screen an overlay covers, in whole pixels.</summary>
internal readonly record struct OverlayCrop(Vector2 From, Vector2 Size) {
    /// <summary>The box (round the anchor) as seen on screen, and so many pixels more on each side. False: behind the camera, off the screen or too small.</summary>
    public static bool TryMake(in Matrix4x4 localToClip, Vector3 min, Vector3 max, Vector2 screen, out OverlayCrop crop, float round = 0) {
        crop = default;
        var from = new Vector2(float.PositiveInfinity);
        var to = new Vector2(float.NegativeInfinity);
        // leave a transparent margin around the silhouette
        min -= new Vector3(0.004f);
        max += new Vector3(0.004f);
        for(var i = 0; i < 8; i++) {
            var corner = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            var clip = Vector4.Transform(new Vector4(corner, 1f), localToClip);
            if(!(clip.W > 0.001f)) return false;
            var pixel = (new Vector2(clip.X, -clip.Y) / clip.W + Vector2.One) * screen * 0.5f;
            from = Vector2.Min(from, pixel);
            to = Vector2.Max(to, pixel);
        }
        from = Vector2.Max(Vector2.Zero, new Vector2(MathF.Floor(from.X - round), MathF.Floor(from.Y - round)));
        to = Vector2.Min(screen, new Vector2(MathF.Ceiling(to.X + round), MathF.Ceiling(to.Y + round)));
        crop = new OverlayCrop(from, to - from);
        return crop.Size.X >= 2f && crop.Size.Y >= 2f;
    }
}

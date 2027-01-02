using System;
using System.Numerics;

namespace Aftertouch.Render;

/// <summary>What a camera's view and projection says about it.</summary>
internal static class Projection {
    /// <summary>How to get from depth to distance: depth = a + b / distance. <paramref name="near"/>: a place in the world
    /// near what's drawn, where it has to be most exact.</summary>
    public static bool TryDistance(in Matrix4x4 m, Vector3 near, out float a, out float b) {
        a = b = 0f;
        var ahead = Direction(new Vector3(m.M14, m.M24, m.M34), Vector3.UnitZ);
        var here = Vector4.Transform(new Vector4(near, 1f), m);
        var one = Vector4.Transform(new Vector4(near + ahead * (1f - here.W), 1f), m);
        var four = Vector4.Transform(new Vector4(near + ahead * (4f - here.W), 1f), m);
        if(!(one.W > 0.01f && four.W > 0.01f && MathF.Abs(one.W - four.W) > 0.01f)) return false;
        b = (one.Z / one.W - four.Z / four.W) / (1f / one.W - 1f / four.W);
        a = one.Z / one.W - b / one.W;
        return float.IsFinite(a + b);
    }

    /// <summary>From a place on the screen to the world: what's there, so many metres deep, is at eye + (x * right + y * up + ahead) * metres (x, y: -1 to 1, up the screen).</summary>
    public static bool TryRays(in Matrix4x4 m, out Vector3 eye, out Vector3 right, out Vector3 up, out Vector3 ahead) {
        // (three planes: how far right, up and deep something is; turned round)
        Vector3 a = new(m.M11, m.M21, m.M31), b = new(m.M12, m.M22, m.M32), c = new(m.M14, m.M24, m.M34);
        var all = Vector3.Dot(a, Vector3.Cross(b, c));
        (right, up, ahead) = (Vector3.Cross(b, c) / all, Vector3.Cross(c, a) / all, Vector3.Cross(a, b) / all);
        eye = -(right * m.M41 + up * m.M42 + ahead * m.M44);
        return MathF.Abs(all) > 1e-9f && float.IsFinite(eye.LengthSquared() + right.LengthSquared() + up.LengthSquared() + ahead.LengthSquared());
    }

    /// <summary>The camera's right, in the world.</summary>
    public static Vector3 Right(in Matrix4x4 m) => Direction(new Vector3(m.M11, m.M21, m.M31), Vector3.UnitX);
    /// <summary>The camera's up, in the world.</summary>
    public static Vector3 Up(in Matrix4x4 m) => Direction(new Vector3(m.M12, m.M22, m.M32), Vector3.UnitY);

    private static Vector3 Direction(Vector3 v, Vector3 otherwise) {
        var length = v.Length();
        return length > 1e-6f ? v / length : otherwise;
    }
}

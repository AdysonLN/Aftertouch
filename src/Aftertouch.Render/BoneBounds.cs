using System;
using System.Numerics;

namespace Aftertouch.Render;

/// <summary>For each bone, the box of the rest vertices it moves. Boxes a whole posed mesh from its bones alone: a vertex
/// moved by several bones lies between where each would put it, so it can't be outside all their boxes.</summary>
internal sealed class BoneBounds {
    private readonly Vector3[] middle, reach;

    public unsafe BoneBounds(ReadOnlySpan<SkinVertex> vertices, int bones) {
        var least = new Vector3[bones];
        var most = new Vector3[bones];
        Array.Fill(least, new Vector3(float.PositiveInfinity));
        Array.Fill(most, new Vector3(float.NegativeInfinity));
        foreach(ref readonly var v in vertices) {
            for(var k = 0; k < SkinVertex.MaxWeights; k++) {
                if(v.WeightsA[k] != 0) Add(v.BonesA[k], v.RestA);
                if(v.Cut > 0 && v.WeightsB[k] != 0) Add(v.BonesB[k], v.RestB);
            }
        }
        middle = new Vector3[bones];
        reach = new Vector3[bones];
        for(var b = 0; b < bones; b++) {
            var any = least[b].X <= most[b].X;
            middle[b] = any ? (least[b] + most[b]) / 2 : Vector3.Zero;
            reach[b] = any ? (most[b] - least[b]) / 2 : new Vector3(-1);   // (moves nothing)
        }

        void Add(int bone, Vector3 at) {
            if(bone >= bones) throw new ArgumentException($"A vertex uses bone {bone}, of {bones}.", nameof(vertices));
            least[bone] = Vector3.Min(least[bone], at);
            most[bone] = Vector3.Max(most[bone], at);
        }
    }

    public int Count => middle.Length;

    public void Box(ReadOnlySpan<Matrix4x4> bones, out Vector3 min, out Vector3 max) {
        min = new Vector3(float.PositiveInfinity);
        max = new Vector3(float.NegativeInfinity);
        for(var b = 0; b < bones.Length; b++) {
            var size = reach[b];
            if(size.X < 0) continue;
            ref readonly var m = ref bones[b];
            var at = Vector3.Transform(middle[b], m);
            var far = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)) * size.X + Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)) * size.Y +
                Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)) * size.Z;
            min = Vector3.Min(min, at - far);
            max = Vector3.Max(max, at + far);
        }
    }
}

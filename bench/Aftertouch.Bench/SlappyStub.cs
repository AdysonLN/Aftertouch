using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using TerraFX.Interop.DirectX;

namespace GrabbySlappy;

// Just enough of Slappy's plugin (GPL-3.0, as of 4734dc9) round its HandPreviewGpu.cs for that to run by itself.
public sealed partial class Plugin {
    private readonly record struct GhostVertex(Vector3 At, float Opacity);
    private sealed record HandPreviewResult(int SkinRead);
    private sealed record NativeGhostGeometry(HandPreviewResult Pose, int Generation, GhostVertex[] Vertices, int[] Indices, Vector3 Min, Vector3 Max, GhostSkinPose? Skin = null);
    private sealed record NativeGhostFrame(NativeGhostGeometry Geometry, Vector3 Anchor, Vector4 Tint, long At);
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct GhostSkinVertex {
        public Vector3 RestA; public fixed byte BonesA[8]; public fixed float WeightsA[8];
        public Vector3 RestB; public fixed byte BonesB[8]; public fixed float WeightsB[8];
        public float Cut, Opacity;
    }
    private sealed class GhostSkinMesh {
        public Vector3[] Middle = [], Reach = [];
        public GhostSkinVertex[] Vertices = [];
        public int[] Indices = [];
    }
    private sealed record GhostSkinPose(GhostSkinMesh Mesh, Matrix4x4[] Bones);
    private const int GhostSkinBones = 256;
    private static float SmoothStep(float x) => x * x * (3 - 2 * x);
    private static Vector3 SafeNormal(Vector3 v, Vector3 or) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : or;
    private static bool CameraPosition(out Vector3 at) { at = default; return false; }
    private static void GhostSkinBox(GhostSkinMesh mesh, Matrix4x4[] bones, out Vector3 min, out Vector3 max) {
        min = new Vector3(float.PositiveInfinity);
        max = new Vector3(float.NegativeInfinity);
        for(var b = 0; b < bones.Length; b++) {
            var reach = mesh.Reach[b];
            if(reach.X < 0) continue;
            ref var m = ref bones[b];
            var at = Vector3.Transform(mesh.Middle[b], m);
            var far = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)) * reach.X + Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)) * reach.Y + Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)) * reach.Z;
            min = Vector3.Min(min, at - far);
            max = Vector3.Max(max, at + far);
        }
    }

    internal sealed unsafe class Bench(Hand hand) : IContender {
        private NativeGhostGpu? gpu;
        private readonly GhostSkinMesh mesh = Mesh(hand);
        private NativeGhostGeometry? geometry;

        private static GhostSkinMesh Mesh(Hand hand) {
            var (middle, reach) = hand.Boxes();
            return new GhostSkinMesh {
                Vertices = MemoryMarshal.Cast<Aftertouch.Render.SkinVertex, GhostSkinVertex>(hand.Vertices).ToArray(), Indices = hand.Indices, Middle = middle, Reach = reach,
            };
        }
        // (it makes everything at the first draw - but its Warm.cs has these compiled by then)
        public void Prepare(ID3D11Device* device) {
            string[] warm = ["DrawFrom", "PoseSkin", "UploadSkin", "InitializeShaders", "InitializeStates", "InitializeTargets"];
            foreach(var method in typeof(NativeGhostGpu).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                if(Array.IndexOf(warm, method.Name) >= 0) RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        public bool Draw(ID3D11DeviceContext* context, World world, Matrix4x4[] bones, long time) {
            gpu ??= new NativeGhostGpu(context);
            if(!ReferenceEquals(geometry?.Skin?.Bones, bones)) {
                GhostSkinBox(mesh, bones, out var min, out var max);
                geometry = new NativeGhostGeometry(new HandPreviewResult(1), 1, [], [], min, max, new GhostSkinPose(mesh, bones));
            }
            return gpu.DrawFrom(context, world.Backbuffer, world.Depth, 0, 0, new NativeGhostFrame(geometry!, world.Anchor, world.Tint, 0), false,
                world.ViewProjection, world.Camera, (long)(time * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        }
        public void Resize() { gpu?.Dispose(); gpu = null; }   // (NativeGhostHost.OnResize)
        public void Dispose() => gpu?.Dispose();
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Bench;

internal unsafe interface IContender : IDisposable {
    void Prepare(ID3D11Device* device);    // (allowed on a worker)
    bool Draw(ID3D11DeviceContext* context, World world, Matrix4x4[] bones, long time);
    void Resize();
}

internal sealed unsafe class Ours(Hand hand) : IContender {
    private OverlayRenderer? renderer;
    private SkinnedMesh? mesh;
    public void Prepare(ID3D11Device* device) {
        renderer = new OverlayRenderer(device);
        mesh = new SkinnedMesh(device, hand.Vertices, hand.Indices, Hand.Bones);
    }
    public bool Draw(ID3D11DeviceContext* context, World world, Matrix4x4[] bones, long time) => renderer!.Draw(context, world.Backbuffer, world.Depth, Vector2.Zero, new OverlayFrame {
        Mesh = mesh!, Bones = bones, Anchor = world.Anchor, Tint = world.Tint, ViewProjection = world.ViewProjection, Camera = world.Camera, Time = time,
    });
    public void Resize() => renderer!.ReleaseTargets();
    public void Dispose() { renderer?.Dispose(); mesh?.Dispose(); }
}

internal static unsafe class Program {
    private static int Main(string[] args) {
        var which = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "Aftertouch";
        var hand = new Hand();
        using var world = new World(args.Contains("--warp"));
        IContender Make() => which switch {
#if SLAPPY
            "Slappy" => new GrabbySlappy.Plugin.Bench(hand),
#endif
            _ => new Ours(hand),
        };
        if(args.Contains("--about")) { Console.WriteLine($"{world.About}\n.NET {Environment.Version}; {hand.Indices.Length / 3} triangles, {Hand.Bones} bones, {world.Width}x{world.Height}"); return 0; }

#if SLAPPY
        if(args.Contains("--compare")) return Compare(world, hand);
#endif
        using var contender = Make();
        var preparing = Stopwatch.GetTimestamp();
        var worker = new Thread(() => contender.Prepare(world.Device));
        worker.Start();
        worker.Join();
        var prepared = Stopwatch.GetElapsedTime(preparing).TotalMilliseconds;

        var time = Stopwatch.GetTimestamp();
        var step = Stopwatch.Frequency / 144;
        var bones = hand.Pose(0);
        double Frame(int n, bool newPose) {
            if(newPose) bones = hand.Pose(n);
            time += step;
            world.GameBefore();
            var start = Stopwatch.GetTimestamp();
            var drew = contender.Draw(world.Context, world, bones, time);
            var took = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(!drew) throw new InvalidOperationException("Nothing drawn.");
            world.GameAfter();
            return took;
        }

        var first = Frame(0, true);
        var second = Frame(1, true);
        for(var i = 0; i < 500; i++) Frame(i, i % 13 == 0);
        GC.Collect();
        // (a new pose every 13 frames, ~11 a second, as Slappy's hand preview)
        var times = new double[3000];
        var before = GC.GetAllocatedBytesForCurrentThread();
        for(var i = 0; i < times.Length; i++) times[i] = Frame(i, false);
        var still = GC.GetAllocatedBytesForCurrentThread() - before;
        var settled = times.Order().ToArray();
        for(var i = 0; i < times.Length; i++) times[i] = Frame(i, i % 13 == 0);
        var moving = times.Order().ToArray();
        contender.Resize();
        var resized = Frame(1, true);
        string Us(double ms) => FormattableString.Invariant($"{ms * 1000,8:0.0}");
        Console.WriteLine(FormattableString.Invariant($"{which,-12} prepare {prepared,6:0.0} ms | first draw {first,7:0.00} ms, second {second,6:0.00}, after resize {resized,6:0.00} | us moving: median {Us(moving[1500])} p99 {Us(moving[2970])} max {Us(moving[^1])} | settled: median {Us(settled[1500])} p99 {Us(settled[2970])} | {still / (double)times.Length:0} B/frame"));
        return 0;
    }

#if SLAPPY
    /// <summary>The same frames drawn by both, pixel by pixel.</summary>
    private static int Compare(World world, Hand hand) {
        using IContender ours = new Ours(hand), theirs = new GrabbySlappy.Plugin.Bench(hand);
        ours.Prepare(world.Device);
        theirs.Prepare(world.Device);
        var time = Stopwatch.GetTimestamp();
        foreach(var (name, metres) in new[] { ("open", 1000f), ("wall through it", 0f), ("wall 2 cm in front", -0.02f), ("wall 60 cm in front", -0.6f) }) {
            for(var n = 0; n < 2; n++) {
                var bones = hand.Pose(n * 5);
                // (long after the last pose: the easing over, and not in question here)
                for(var settle = 0; settle < 2; settle++) { time += Stopwatch.Frequency; Shot(theirs, bones); Shot(ours, bones); }
                byte[] empty = Shot(null, bones), a = Shot(theirs, bones), b = Shot(ours, bones);
                int drawnTheirs = 0, drawnOurs = 0, differ = 0, most = 0;
                for(var i = 0; i < a.Length; i += 4) {
                    int d = 0, da = 0, db = 0;
                    for(var c = 0; c < 3; c++) {
                        d = Math.Max(d, Math.Abs(a[i + c] - b[i + c]));
                        da |= a[i + c] ^ empty[i + c];
                        db |= b[i + c] ^ empty[i + c];
                    }
                    if(da != 0) drawnTheirs++;
                    if(db != 0) drawnOurs++;
                    if(d > 1) differ++;
                    most = Math.Max(most, d);
                }
                Console.WriteLine($"{name,-20} pose {n}: pixels drawn {drawnTheirs} / {drawnOurs}, differing by more than 1 of 255: {differ}, most {most}");
            }
            byte[] Shot(IContender? by, Matrix4x4[] bones) {
                world.GameBefore(world.DepthAt(metres));
                by?.Draw(world.Context, world, bones, time);
                return world.Pixels();
            }
        }
        return 0;
    }
#endif
}

/// <summary>A made-up hand: tubes along chains of bones, with blended joints and a cut at the wrist.</summary>
internal sealed unsafe class Hand {
    public const int Bones = 60;
    private const int Rings = 48, Sides = 24, Chains = 5;
    public readonly SkinVertex[] Vertices;
    public readonly int[] Indices;

    public Hand() {
        var vertices = new List<SkinVertex>();
        var indices = new List<int>();
        for(var chain = 0; chain < Chains; chain++) {
            var start = vertices.Count;
            for(var ring = 0; ring < Rings; ring++) {
                var along = ring / (float)(Rings - 1);
                for(var side = 0; side < Sides; side++) {
                    var (sin, cos) = MathF.SinCos(side * MathF.Tau / Sides);
                    var bone = along * (Bones / Chains - 1.001f);
                    SkinVertex v = default;
                    v.RestA = new Vector3((chain - 2) * 0.025f + cos * 0.009f, along * 0.16f, sin * 0.009f);
                    v.BonesA[0] = (byte)(chain * (Bones / Chains) + (int)bone);
                    v.BonesA[1] = (byte)(v.BonesA[0] + 1);
                    v.WeightsA[1] = bone - (int)bone;
                    v.WeightsA[0] = 1 - v.WeightsA[1];
                    v.Opacity = Math.Clamp(along * 4f, 0f, 1f);
                    if(ring == 0) {   // (as if cut: between two points)
                        v.RestB = v.RestA + new Vector3(0, 0.002f, 0);
                        v.BonesB[0] = v.BonesA[0];
                        v.WeightsB[0] = 1;
                        v.Cut = 0.5f;
                    }
                    vertices.Add(v);
                    if(ring == 0) continue;
                    int a = start + (ring - 1) * Sides + side, b = start + (ring - 1) * Sides + (side + 1) % Sides;
                    indices.AddRange([a, b, a + Sides, b, b + Sides, a + Sides]);
                }
            }
        }
        Vertices = vertices.ToArray();
        Indices = indices.ToArray();
    }

    public Matrix4x4[] Pose(int n) {
        var bones = new Matrix4x4[Bones];
        for(var b = 0; b < Bones; b++) {
            var along = b % (Bones / Chains) / (float)(Bones / Chains);
            var bend = Matrix4x4.CreateRotationX(along * (0.5f + 0.4f * MathF.Sin(n * 0.7f + b / (Bones / Chains))));
            bones[b] = bend * Matrix4x4.CreateRotationZ(0.3f * MathF.Sin(n * 0.3f)) * Matrix4x4.CreateTranslation(0, -0.08f, 0);
        }
        return bones;
    }

    public (Vector3[] Middle, Vector3[] Reach) Boxes() {
        var least = Enumerable.Repeat(new Vector3(float.PositiveInfinity), Bones).ToArray();
        var most = Enumerable.Repeat(new Vector3(float.NegativeInfinity), Bones).ToArray();
        foreach(var v in Vertices)
            for(var k = 0; k < SkinVertex.MaxWeights; k++) {
                if(v.WeightsA[k] != 0) { least[v.BonesA[k]] = Vector3.Min(least[v.BonesA[k]], v.RestA); most[v.BonesA[k]] = Vector3.Max(most[v.BonesA[k]], v.RestA); }
                if(v.Cut > 0 && v.WeightsB[k] != 0) { least[v.BonesB[k]] = Vector3.Min(least[v.BonesB[k]], v.RestB); most[v.BonesB[k]] = Vector3.Max(most[v.BonesB[k]], v.RestB); }
            }
        return (least.Zip(most, (a, b) => a.X <= b.X ? (a + b) / 2 : Vector3.Zero).ToArray(), least.Zip(most, (a, b) => a.X <= b.X ? (b - a) / 2 : new Vector3(-1)).ToArray());
    }
}

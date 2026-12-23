using System;
using System.Threading;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Render;

/// <summary>
/// A mesh kept on the graphics card in its rest pose, so each pose only sends its bones. Make it on a worker thread:
/// uploading it during a frame is a hitch. It can be disposed from any thread, also while it is being drawn.
/// </summary>
public sealed unsafe class SkinnedMesh : IDisposable {
    /// <summary>The most bones one mesh can have.</summary>
    public const int MaxBones = 256;

    internal readonly Lock Gate = new();
    internal readonly BoneBounds Bounds;
    internal readonly int IndexCount;
    internal ID3D11Buffer* Vertices, Indices;

    /// <param name="device">The game's device.</param>
    /// <param name="vertices">The vertices in the rest pose.</param>
    /// <param name="indices">Three for each triangle.</param>
    /// <param name="boneCount">How many bones each pose of it will have.</param>
    public SkinnedMesh(ID3D11Device* device, ReadOnlySpan<SkinVertex> vertices, ReadOnlySpan<int> indices, int boneCount) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        ArgumentOutOfRangeException.ThrowIfLessThan(boneCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(boneCount, MaxBones);
        if(vertices.IsEmpty || indices.IsEmpty || indices.Length % 3 != 0) throw new ArgumentException("Needs vertices, and three indices for each triangle.");
        foreach(var index in indices)
            if((uint)index >= (uint)vertices.Length) throw new ArgumentException($"An index is {index}, of {vertices.Length} vertices.", nameof(indices));
        Bounds = new BoneBounds(vertices, boneCount);
        IndexCount = indices.Length;
        try {
            fixed(SkinVertex* data = vertices) Vertices = D3D.Immutable(device, data, (long)vertices.Length * sizeof(SkinVertex), D3D11_BIND_VERTEX_BUFFER);
            fixed(int* data = indices) Indices = D3D.Immutable(device, data, (long)indices.Length * sizeof(int), D3D11_BIND_INDEX_BUFFER);
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>Above 0, the mesh is a band that fades out toward both ends, this steeply: each vertex's
    /// <see cref="SkinVertex.Opacity"/> is then how far along the band it is, -1 to 1, and the fade is worked out for every
    /// pixel. So it's smooth on a sleeve of a few big triangles too. 0: opacity is opacity.</summary>
    public float EndFade { get; init; }

    /// <summary>How many bones each pose has.</summary>
    public int BoneCount => Bounds.Count;

    /// <inheritdoc/>
    public void Dispose() {
        lock(Gate) {
            D3D.Release(ref Vertices);
            D3D.Release(ref Indices);
        }
    }
}

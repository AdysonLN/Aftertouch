using System.Numerics;
using System.Runtime.InteropServices;

namespace Aftertouch.Render;

/// <summary>
/// A vertex in the rest pose with up to eight bones. Where a triangle was cut, the vertex lies between two others
/// (<see cref="Cut"/> of the way from A to B): both are posed, then met part way. Any other vertex leaves
/// <see cref="Cut"/> at 0 and B empty. Each end's weights have to add up to 1.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct SkinVertex {
    /// <summary>How many bones can move one end.</summary>
    public const int MaxWeights = 8;

    /// <summary>End A's place in the rest pose.</summary>
    public Vector3 RestA;
    /// <summary>End A's bones, as indices into the pose.</summary>
    public fixed byte BonesA[MaxWeights];
    /// <summary>How much each of end A's bones moves it.</summary>
    public fixed float WeightsA[MaxWeights];
    /// <summary>End B's place in the rest pose.</summary>
    public Vector3 RestB;
    /// <summary>End B's bones.</summary>
    public fixed byte BonesB[MaxWeights];
    /// <summary>End B's weights.</summary>
    public fixed float WeightsB[MaxWeights];
    /// <summary>How far from A to B, 0 to 1.</summary>
    public float Cut;
    /// <summary>0 to 1, times the overlay's own opacity. In a band (<see cref="SkinnedMesh.EndFade"/>): how far along it, -1 to 1.</summary>
    public float Opacity;
}

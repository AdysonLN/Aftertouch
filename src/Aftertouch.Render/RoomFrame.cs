using System.Numerics;
using System.Runtime.InteropServices;

namespace Aftertouch.Render;

/// <summary>What the camera's in, or looks down into: a pool's water, a room full of steam.</summary>
public readonly struct RoomFrame {
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>Where the camera is.</summary>
    public required Vector3 Eye { get; init; }
    /// <summary>Where it stands, how it's turned (its own axes to the world's), how big it is. Its own: x along, y across, z up.</summary>
    public required Vector3 At { get; init; }
    /// <inheritdoc cref="At"/>
    public required Quaternion Turn { get; init; }
    /// <inheritdoc cref="At"/>
    public required float Scale { get; init; }
    /// <summary>A room with steam in it. False: water.</summary>
    public bool Steams { get; init; }
    /// <summary>Water: half how long, half how wide, how round its corners are, and how square it is if it's no rectangle (0: it is one). A room: how wide (half), how long (half), how high its middle, its floor.</summary>
    public required Vector4 Shape { get; init; }
    /// <summary>Water: how high it stands, its floor, how stirred it is (0 to 1), how deep it's to look (metres; 0: as deep as it is). A room: how far back its stones are, how much rises off them (0 to 1).</summary>
    public required Vector4 Level { get; init; }
    /// <summary>The water's colour, the steam's. W: how much of it, 0 to 1.</summary>
    public required Vector4 Colour { get; init; }
    /// <summary>Lamps in it: their colour, how bright (W).</summary>
    public Vector4 Lamp { get; init; }
    /// <summary>Drops on the glass, 0 to 1: after it's been under.</summary>
    public float Drops { get; init; }
    /// <summary>How much of the moving about is left out, 0 to 1.</summary>
    public float Calm { get; init; }
    /// <summary>Seconds, from any start: what makes the waves run. The same as the water's own.</summary>
    public required float Time { get; init; }
}

/// <summary>What Room.hlsl is told, as it's laid out there.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RoomConstants {
    public Matrix4x4 Back;
    public Vector4 Depth;
    public Vector2 Size, Texels;
    public Vector4 AcrossX, AcrossY, AcrossZ, Ahead, Shape, Level, Colour, Lamp, Look;

    /// <summary>False: there's no seeing through that camera.</summary>
    public static bool TryMake(in RoomFrame f, Vector4 depth, Vector2 size, Vector2 texels, out RoomConstants to) {
        to = default;
        // (from the camera on: the world's own numbers are too long for a shader's)
        if(!(f.Scale > 1e-3f) || !Matrix4x4.Invert(Matrix4x4.CreateTranslation(f.Eye) * f.ViewProjection, out var back)) return false;
        var middle = Vector4.Transform(new Vector4(0, 0, 0.5f, 1), back);
        if(!(System.MathF.Abs(middle.W) > 1e-9f)) return false;
        var ahead = Vector3.Normalize(new Vector3(middle.X, middle.Y, middle.Z) / middle.W);
        var own = Quaternion.Inverse(f.Turn);
        Vector3 x = Vector3.Transform(Vector3.UnitX, f.Turn) / f.Scale, y = Vector3.Transform(Vector3.UnitY, f.Turn) / f.Scale, z = Vector3.Transform(Vector3.UnitZ, f.Turn) / f.Scale;
        var eye = Vector3.Transform(f.Eye - f.At, own) / f.Scale;
        to = new RoomConstants {
            Back = back, Depth = depth, Size = size, Texels = texels, AcrossX = new(x, eye.X), AcrossY = new(y, eye.Y), AcrossZ = new(z, eye.Z), Ahead = new(ahead, f.Scale),
            Shape = f.Shape, Level = f.Level, Colour = f.Colour, Lamp = f.Lamp, Look = new(f.Time, f.Steams ? 1 : 0, f.Drops, f.Calm),
        };
        return float.IsFinite(eye.LengthSquared() + ahead.LengthSquared());
    }
}

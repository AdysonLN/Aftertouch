using System;
using System.IO;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Render;

internal static unsafe class D3D {
    public static void Check(HRESULT result, string action) {
        if(result.FAILED) throw new InvalidOperationException($"Couldn't {action} (0x{result.Value:X8}).");
    }

    public static void Release<T>(ref T* value) where T : unmanaged {
        if(value == null) return;
        ((IUnknown*)value)->Release();
        value = null;
    }

    public static byte[] Shader(string name) {
        using var stream = typeof(D3D).Assembly.GetManifestResourceStream($"Aftertouch.Render.{name}.cso")
            ?? throw new InvalidOperationException($"The shader {name} is missing from the assembly.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static ID3D11Buffer* Immutable(ID3D11Device* device, void* data, long size, D3D11_BIND_FLAG binding) {
        D3D11_BUFFER_DESC desc = new() { ByteWidth = checked((uint)size), Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE, BindFlags = (uint)binding };
        D3D11_SUBRESOURCE_DATA from = new() { pSysMem = data };
        ID3D11Buffer* buffer = null;
        Check(device->CreateBuffer(&desc, &from, &buffer), "create a mesh buffer");
        return buffer;
    }

    public static ID3D11Buffer* Constants(ID3D11Device* device, int size) {
        D3D11_BUFFER_DESC desc = new() {
            ByteWidth = (uint)size, Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC, BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* buffer = null;
        Check(device->CreateBuffer(&desc, null, &buffer), "create a constant buffer");
        return buffer;
    }
}

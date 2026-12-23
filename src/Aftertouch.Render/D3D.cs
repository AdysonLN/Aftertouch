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

    public static void Write(ID3D11DeviceContext* c, ID3D11Buffer* buffer, void* data, int length) {
        D3D11_MAPPED_SUBRESOURCE map;
        Check(c->Map((ID3D11Resource*)buffer, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &map), "write a buffer");
        Buffer.MemoryCopy(data, map.pData, length, length);
        c->Unmap((ID3D11Resource*)buffer, 0);
    }

    public static ID3D11PixelShader* PixelShader(ID3D11Device* device, string name) {
        var bytes = Shader(name);
        ID3D11PixelShader* ps;
        fixed(byte* code = bytes) Check(device->CreatePixelShader(code, (nuint)bytes.Length, null, &ps), $"create the shader {name}");
        return ps;
    }

    public static ID3D11RasterizerState* BothSides(ID3D11Device* device) {
        var desc = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID, CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE, DepthClipEnable = true };
        ID3D11RasterizerState* state;
        Check(device->CreateRasterizerState(&desc, &state), "create the raster state");
        return state;
    }

    public static ID3D11BlendState* AlphaBlend(ID3D11Device* device) {
        var desc = new D3D11_BLEND_DESC();
        desc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable = true, SrcBlend = D3D11_BLEND.D3D11_BLEND_SRC_ALPHA, DestBlend = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA,
            BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE,
            DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 15,
        };
        ID3D11BlendState* state;
        Check(device->CreateBlendState(&desc, &state), "create the blend state");
        return state;
    }

    public static ID3D11DepthStencilState* DepthState(ID3D11Device* device, bool enabled, D3D11_COMPARISON_FUNC comparison) {
        var keep = new D3D11_DEPTH_STENCILOP_DESC {
            StencilFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP, StencilDepthFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP,
            StencilPassOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP, StencilFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS,
        };
        var desc = new D3D11_DEPTH_STENCIL_DESC {
            DepthEnable = enabled, DepthWriteMask = enabled ? D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ALL : D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO,
            DepthFunc = comparison, FrontFace = keep, BackFace = keep,
        };
        ID3D11DepthStencilState* state;
        Check(device->CreateDepthStencilState(&desc, &state), "create a depth state");
        return state;
    }
}

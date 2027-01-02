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

    /// <summary>That shader is in the assembly.</summary>
    public static bool Has(string name) => typeof(D3D).Assembly.GetManifestResourceInfo($"Aftertouch.Render.{name}.cso") != null;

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

    public static ID3D11VertexShader* VertexShader(ID3D11Device* device, string name, out byte[] bytes) {
        bytes = Shader(name);
        ID3D11VertexShader* vs;
        fixed(byte* code = bytes) Check(device->CreateVertexShader(code, (nuint)bytes.Length, null, &vs), $"create the shader {name}");
        return vs;
    }

    /// <summary>One sprite an instance: a place, a size and two times four more numbers.</summary>
    public static ID3D11InputLayout* SpriteLayout(ID3D11Device* device, byte[] vertexShader) {
        fixed(byte* bytes = vertexShader, position = "POSITION\0"u8, other = "TEXCOORD\0"u8) {
            const D3D11_INPUT_CLASSIFICATION each = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_INSTANCE_DATA;
            var elements = stackalloc D3D11_INPUT_ELEMENT_DESC[] {
                new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, AlignedByteOffset = 12, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, SemanticIndex = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 16, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, SemanticIndex = 2, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 32, InputSlotClass = each, InstanceDataStepRate = 1 },
            };
            ID3D11InputLayout* input;
            Check(device->CreateInputLayout(elements, 4, bytes, (nuint)vertexShader.Length, &input), "create the sprites' layout");
            return input;
        }
    }

    /// <summary>Room for so many of them, written anew each frame.</summary>
    public static ID3D11Buffer* Instances(ID3D11Device* device, int capacity, int size) {
        var desc = new D3D11_BUFFER_DESC {
            ByteWidth = checked((uint)(capacity * size)), Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_VERTEX_BUFFER, CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* buffer;
        Check(device->CreateBuffer(&desc, null, &buffer), "create the sprites' buffer");
        return buffer;
    }

    public static ID3D11SamplerState* LinearSampler(ID3D11Device* device) {
        var desc = new D3D11_SAMPLER_DESC {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER, MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* state;
        Check(device->CreateSamplerState(&desc, &state), "create the sampler");
        return state;
    }

    /// <summary>A texture to copy the screen, or some of it, into - with <paramref name="mips"/>, every smaller size of it too, made by
    /// GenerateMips. False: not with this format.</summary>
    public static bool TryPicture(ID3D11Device* device, uint width, uint height, DXGI_FORMAT format, bool mips, out ID3D11Texture2D* texture, out ID3D11ShaderResourceView* view) {
        texture = null;
        view = null;
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = width, Height = height, MipLevels = mips ? 0u : 1u, ArraySize = 1, Format = format, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | (mips ? D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET : 0)),
            MiscFlags = mips ? (uint)D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_GENERATE_MIPS : 0u,
        };
        ID3D11Texture2D* made = null;
        if(device->CreateTexture2D(&desc, null, &made).FAILED) return false;
        ID3D11ShaderResourceView* seen = null;
        if(device->CreateShaderResourceView((ID3D11Resource*)made, null, &seen).FAILED) {
            Release(ref made);
            return false;
        }
        texture = made;
        view = seen;
        return true;
    }

    /// <summary>A small screen and depth, and a context that only records: to run a renderer once, unseen.</summary>
    public static void RehearsalStage(ID3D11Device* device, ID3D11DeviceContext** context, ID3D11Texture2D** screen, ID3D11Texture2D** depth) {
        Check(device->CreateDeferredContext(0, context), "create a context to rehearse on");
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = 16, Height = 16, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0), BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        };
        Check(device->CreateTexture2D(&desc, null, screen), "create a screen to rehearse on");
        desc.Format = DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS;
        desc.BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
        Check(device->CreateTexture2D(&desc, null, depth), "create a depth to rehearse with");
    }

    public static ID3D11RasterizerState* BothSides(ID3D11Device* device) {
        var desc = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID, CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE, DepthClipEnable = true };
        ID3D11RasterizerState* state;
        Check(device->CreateRasterizerState(&desc, &state), "create the raster state");
        return state;
    }

    /// <summary>Drawn over what's there. Its alpha stays: the game goes on with the picture after.</summary>
    public static ID3D11BlendState* AlphaBlend(ID3D11Device* device) {
        var desc = new D3D11_BLEND_DESC();
        desc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable = true, SrcBlend = D3D11_BLEND.D3D11_BLEND_SRC_ALPHA, DestBlend = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA,
            BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE,
            DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 7,
        };
        ID3D11BlendState* state;
        Check(device->CreateBlendState(&desc, &state), "create the blend state");
        return state;
    }

    /// <summary>What's drawn instead of what was there. The screen's alpha stays.</summary>
    public static ID3D11BlendState* Replace(ID3D11Device* device) {
        var desc = new D3D11_BLEND_DESC();
        desc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            SrcBlend = D3D11_BLEND.D3D11_BLEND_ONE, DestBlend = D3D11_BLEND.D3D11_BLEND_ZERO, BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE, DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_ZERO, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            RenderTargetWriteMask = 7,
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

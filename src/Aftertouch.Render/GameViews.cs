using System.Numerics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>A renderer's views of the game's context, backbuffer and scene depth, kept from frame to frame. Each view keeps
/// its texture alive, so an address can't come to mean another one - until <see cref="ReleaseTargets"/>.</summary>
internal unsafe struct GameViews(ID3D11Device* device) {
    private readonly ID3D11Device* device = device;
    private ID3D11DeviceContext1* immediate1;
    private ID3D11DeviceContext* immediateSeen;
    private ID3D11Texture2D* backbufferSeen, sceneDepthSeen;
    private ID3D11RenderTargetView* backbufferView;
    private ID3D11ShaderResourceView* sceneDepthView;

    public ID3D11DeviceContext1* Context(ID3D11DeviceContext* immediate) {
        if(immediateSeen == immediate) return immediate1;
        ReleaseContext();
        ID3D11DeviceContext1* c;
        D3D.Check(immediate->QueryInterface(Windows.__uuidof<ID3D11DeviceContext1>(), (void**)&c), "get D3D 11.1");
        immediateSeen = immediate;
        return immediate1 = c;
    }

    public ID3D11RenderTargetView* Backbuffer(ID3D11Texture2D* texture) {
        if(texture == backbufferSeen) return backbufferView;
        D3D.Release(ref backbufferView);
        backbufferSeen = null;
        ID3D11RenderTargetView* view;
        D3D.Check(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &view), "create a view of the backbuffer");
        backbufferSeen = texture;
        return backbufferView = view;
    }

    /// <summary>Null: there is none, or it can't be read.</summary>
    public ID3D11ShaderResourceView* SceneDepth(ID3D11Texture2D* texture, out Vector2 size) {
        size = default;
        if(texture == null) return null;
        D3D11_TEXTURE2D_DESC desc;
        texture->GetDesc(&desc);
        size = new Vector2(desc.Width, desc.Height);
        if(texture == sceneDepthSeen) return sceneDepthView;
        D3D.Release(ref sceneDepthView);
        sceneDepthSeen = null;
        var format = desc.Format switch {
            DXGI_FORMAT_R32_TYPELESS => DXGI_FORMAT_R32_FLOAT,
            DXGI_FORMAT_R24G8_TYPELESS => DXGI_FORMAT_R24_UNORM_X8_TYPELESS,
            DXGI_FORMAT_R32G8X24_TYPELESS => DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS,
            DXGI_FORMAT_R16_TYPELESS => DXGI_FORMAT_R16_UNORM,
            _ => DXGI_FORMAT_UNKNOWN,
        };
        if(format == DXGI_FORMAT_UNKNOWN || desc.SampleDesc.Count != 1 || (desc.BindFlags & (uint)D3D11_BIND_SHADER_RESOURCE) == 0) return null;
        var view = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = format, ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D };
        view.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* made;
        if(device->CreateShaderResourceView((ID3D11Resource*)texture, &view, &made).FAILED) return null;
        sceneDepthSeen = texture;
        return sceneDepthView = made;
    }

    /// <summary>How many scene depth texels there are to a pixel of the screen.</summary>
    /// <param name="used">The part of the texture the scene was drawn to. Zero: all of it.</param>
    /// <param name="texture">The texture's size.</param>
    /// <param name="screen">The screen's.</param>
    public static Vector2 TexelsPerPixel(Vector2 used, Vector2 texture, Vector2 screen) =>
        new Vector2(used.X > 0 ? float.Min(used.X, texture.X) : texture.X, used.Y > 0 ? float.Min(used.Y, texture.Y) : texture.Y) / screen;

    public void ReleaseTargets() {
        D3D.Release(ref backbufferView);
        D3D.Release(ref sceneDepthView);
        backbufferSeen = sceneDepthSeen = null;
    }

    public void ReleaseContext() {
        D3D.Release(ref immediate1);
        immediateSeen = null;
    }
}

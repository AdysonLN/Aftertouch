using System;
using System.Numerics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>The picture an overlay is drawn into before it goes onto the screen. Small to begin with, and made bigger the
/// first time something covers more of the screen: stretched from a small one, that had steps for edges.</summary>
internal sealed unsafe class OverlayTile : IDisposable {
    private const int Least = 384;
    private readonly ID3D11Device* device;   // (the renderer's: it holds on to it)
    private ID3D11RenderTargetView* target;
    private ID3D11ShaderResourceView* view;
    private ID3D11DepthStencilView* depth;
    private bool full;                       // (the card had no room for a bigger one: not asked again)

    public OverlayTile(ID3D11Device* device) {
        this.device = device;
        D3D.Check(Make(new Vector2(Least)), "create the overlay's tile");
    }

    public Vector2 Size { get; private set; }
    public ID3D11RenderTargetView* Target => target;
    public ID3D11ShaderResourceView* View => view;
    public ID3D11DepthStencilView* Depth => depth;

    /// <summary>How much of it to draw something this big on the screen with: half as many pixels again each way, which
    /// smooths its edges, as far as the screen's own size goes. So it's never stretched.</summary>
    public Vector2 For(Vector2 crop, Vector2 screen) {
        var wanted = Vector2.Clamp(new Vector2(MathF.Ceiling(crop.X * 1.5f), MathF.Ceiling(crop.Y * 1.5f)), new Vector2(96), Vector2.Max(screen, new Vector2(Least)));
        // (doubled each time: coming closer to something would make a new one every few frames otherwise)
        if(!full && (wanted.X > Size.X || wanted.Y > Size.Y)) full = Make(new Vector2(Grown(Size.X, wanted.X, screen.X), Grown(Size.Y, wanted.Y, screen.Y))).FAILED;
        return Vector2.Min(wanted, Size);
    }

    private static float Grown(float now, float wanted, float most) {
        var size = now;
        while(size < wanted) size *= 2;
        return size > now ? MathF.Max(MathF.Min(size, most), now) : now;
    }

    private HRESULT Make(Vector2 size) {
        ID3D11Texture2D* picture = null, deep = null;
        ID3D11RenderTargetView* newTarget = null;
        ID3D11ShaderResourceView* newView = null;
        ID3D11DepthStencilView* newDepth = null;
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = (uint)size.X, Height = (uint)size.Y, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_R8G8B8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)(D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE),
        };
        var made = device->CreateTexture2D(&desc, null, &picture);
        desc.Format = DXGI_FORMAT_D32_FLOAT;
        desc.BindFlags = (uint)D3D11_BIND_DEPTH_STENCIL;
        if(made.SUCCEEDED) made = device->CreateTexture2D(&desc, null, &deep);
        if(made.SUCCEEDED) made = device->CreateRenderTargetView((ID3D11Resource*)picture, null, &newTarget);
        if(made.SUCCEEDED) made = device->CreateShaderResourceView((ID3D11Resource*)picture, null, &newView);
        if(made.SUCCEEDED) made = device->CreateDepthStencilView((ID3D11Resource*)deep, null, &newDepth);
        D3D.Release(ref deep);
        D3D.Release(ref picture);
        if(made.FAILED) {
            D3D.Release(ref newDepth); D3D.Release(ref newView); D3D.Release(ref newTarget);
            return made;
        }
        Dispose();
        target = newTarget;
        view = newView;
        depth = newDepth;
        Size = size;
        return made;
    }

    public void Dispose() { D3D.Release(ref depth); D3D.Release(ref view); D3D.Release(ref target); }
}

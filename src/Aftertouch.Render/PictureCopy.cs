using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Render;

/// <summary>The screen so far and every smaller size of it: what's drawn onto it can't be read at the same time.</summary>
internal unsafe struct PictureCopy(ID3D11Device* device) {
    private readonly ID3D11Device* device = device;
    private ID3D11Texture2D* texture;
    private ID3D11ShaderResourceView* view;
    private (uint Width, uint Height, DXGI_FORMAT Format) madeFor;

    public readonly ID3D11Texture2D* Texture => texture;
    public readonly ID3D11ShaderResourceView* View => view;

    /// <summary>Room for it. False: not with this format.</summary>
    public bool Fit(in D3D11_TEXTURE2D_DESC back) {
        var wanted = (back.Width, back.Height, back.Format);
        if(madeFor == wanted) return view != null;
        Release();
        madeFor = wanted;
        return D3D.TryPicture(device, back.Width, back.Height, back.Format, true, out texture, out view);
    }

    public readonly void Take(ID3D11DeviceContext* c, ID3D11Texture2D* backbuffer) {
        c->CopySubresourceRegion((ID3D11Resource*)texture, 0, 0, 0, 0, (ID3D11Resource*)backbuffer, 0, null);
        c->GenerateMips(view);
    }

    public void Release() {
        D3D.Release(ref view);
        D3D.Release(ref texture);
        madeFor = default;
    }
}

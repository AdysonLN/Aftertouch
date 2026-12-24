using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Render;

/// <summary>The screen so far and every smaller size of it: what's drawn onto it can't be read at the same time.</summary>
internal unsafe struct PictureCopy(ID3D11Device* device) {
    private readonly ID3D11Device* device = device;
    private ID3D11Texture2D* texture;
    private ID3D11ShaderResourceView* view, half;            // (half: only the first two sizes)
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

    /// <summary>Only it at half the size, onto <paramref name="to"/>. The smaller sizes stay as they were.</summary>
    public void TakeHalf(ID3D11DeviceContext* c, ID3D11Texture2D* backbuffer, ID3D11Texture2D* to) {
        if(half == null) {
            var two = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = madeFor.Format, ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D };
            two.Texture2D.MipLevels = 2;
            ID3D11ShaderResourceView* made;
            if(device->CreateShaderResourceView((ID3D11Resource*)texture, &two, &made).SUCCEEDED) half = made;
        }
        c->CopySubresourceRegion((ID3D11Resource*)texture, 0, 0, 0, 0, (ID3D11Resource*)backbuffer, 0, null);
        c->GenerateMips(half != null ? half : view);
        c->CopySubresourceRegion((ID3D11Resource*)to, 0, 0, 0, 0, (ID3D11Resource*)texture, 1, null);
    }

    public void Release() {
        D3D.Release(ref half);
        D3D.Release(ref view);
        D3D.Release(ref texture);
        madeFor = default;
    }
}

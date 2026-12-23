using TerraFX.Interop.DirectX;

namespace Aftertouch.Render;

/// <summary>What <see cref="EffectRenderer"/> and <see cref="ScreenRenderer"/> change besides what <see cref="SavedState"/> covers. Only on the stack: it
/// holds references until <see cref="Restore"/>.</summary>
internal unsafe struct SavedTextures {
    private ID3D11ShaderResourceView* vs0, vs1, vs2, ps1, ps2, ps3;
    private ID3D11SamplerState* sampler;

    public static SavedTextures Take(ID3D11DeviceContext1* c) {
        var s = default(SavedTextures);
        // (three fields in a row, as the call fills them)
        c->VSGetShaderResources(0, 3, &s.vs0);
        c->PSGetShaderResources(1, 3, &s.ps1);
        c->VSGetSamplers(0, 1, &s.sampler);
        return s;
    }

    /// <summary>After <see cref="SavedState.Restore"/>, for the same reason as there: the targets first.</summary>
    public void Restore(ID3D11DeviceContext1* c) {
        fixed(SavedTextures* s = &this) {
            c->VSSetShaderResources(0, 3, &s->vs0);
            c->PSSetShaderResources(1, 3, &s->ps1);
            c->VSSetSamplers(0, 1, &s->sampler);
        }
        D3D.Release(ref vs0); D3D.Release(ref vs1); D3D.Release(ref vs2); D3D.Release(ref ps1); D3D.Release(ref ps2); D3D.Release(ref ps3);
        D3D.Release(ref sampler);
    }
}

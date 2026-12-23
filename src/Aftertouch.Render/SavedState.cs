using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Render;

/// <summary>The parts of a context's state that <see cref="OverlayRenderer"/> changes, taken before and put back after.
/// Only on the stack: it holds references until <see cref="Restore"/>.</summary>
internal unsafe struct SavedState {
    private const int Targets = 8, Viewports = 16;

    [InlineArray(Targets)] private struct TargetViews { private nint first; }
    [InlineArray(Viewports)] private struct ViewportList { private D3D11_VIEWPORT first; }

    private TargetViews targets;
    private ViewportList viewports;
    private ID3D11DepthStencilView* depth;
    private ID3D11DepthStencilState* depthState;
    private ID3D11BlendState* blend;
    private ID3D11RasterizerState* raster;
    private ID3D11InputLayout* layout;
    private ID3D11Buffer* vertices, indices, vsFrame, vsBones, psFrame;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11GeometryShader* gs;
    private ID3D11HullShader* hs;
    private ID3D11DomainShader* ds;
    private ID3D11ShaderResourceView* image;
    private ID3D11SamplerState* sampler;
    private ID3D11Predicate* predicate;
    private BOOL predicateValue;
    private D3D_PRIMITIVE_TOPOLOGY topology;
    private DXGI_FORMAT indexFormat;
    private uint stencil, sampleMask, viewportCount, stride, offset, indexOffset;
    // (where in the buffer each constant buffer was bound: only the 11.1 calls tell)
    private uint vsFrameFirst, vsFrameCount, vsBonesFirst, vsBonesCount, psFrameFirst, psFrameCount;
    private fixed float blendFactor[4];

    public static void Take(ID3D11DeviceContext1* c, out SavedState saved) {
        Unsafe.SkipInit(out saved);
        fixed(SavedState* s = &saved) {
            c->OMGetRenderTargets(Targets, (ID3D11RenderTargetView**)&s->targets, &s->depth);
            c->OMGetDepthStencilState(&s->depthState, &s->stencil);
            c->OMGetBlendState(&s->blend, s->blendFactor, &s->sampleMask);
            c->RSGetState(&s->raster);
            s->viewportCount = Viewports;
            c->RSGetViewports(&s->viewportCount, (D3D11_VIEWPORT*)&s->viewports);
            c->IAGetInputLayout(&s->layout);
            c->IAGetPrimitiveTopology(&s->topology);
            c->IAGetVertexBuffers(0, 1, &s->vertices, &s->stride, &s->offset);
            c->IAGetIndexBuffer(&s->indices, &s->indexFormat, &s->indexOffset);
            // (the game has no use for shader class instances)
            c->VSGetShader(&s->vs, null, null);
            c->PSGetShader(&s->ps, null, null);
            c->GSGetShader(&s->gs, null, null);
            c->HSGetShader(&s->hs, null, null);
            c->DSGetShader(&s->ds, null, null);
            c->VSGetConstantBuffers1(0, 1, &s->vsFrame, &s->vsFrameFirst, &s->vsFrameCount);
            c->VSGetConstantBuffers1(1, 1, &s->vsBones, &s->vsBonesFirst, &s->vsBonesCount);
            c->PSGetConstantBuffers1(0, 1, &s->psFrame, &s->psFrameFirst, &s->psFrameCount);
            c->PSGetShaderResources(0, 1, &s->image);
            c->PSGetSamplers(0, 1, &s->sampler);
            c->GetPredication(&s->predicate, &s->predicateValue);
        }
    }

    public void Restore(ID3D11DeviceContext1* c) {
        fixed(SavedState* s = &this) {
            // (the targets first: a texture can't be read while it's still being drawn to)
            c->OMSetRenderTargets(Targets, (ID3D11RenderTargetView**)&s->targets, s->depth);
            c->OMSetDepthStencilState(s->depthState, s->stencil);
            c->OMSetBlendState(s->blend, s->blendFactor, s->sampleMask);
            c->RSSetState(s->raster);
            c->RSSetViewports(s->viewportCount, (D3D11_VIEWPORT*)&s->viewports);
            c->IASetInputLayout(s->layout);
            c->IASetPrimitiveTopology(s->topology);
            c->IASetVertexBuffers(0, 1, &s->vertices, &s->stride, &s->offset);
            c->IASetIndexBuffer(s->indices, s->indexFormat, s->indexOffset);
            c->VSSetShader(s->vs, null, 0);
            c->PSSetShader(s->ps, null, 0);
            if(s->gs != null) c->GSSetShader(s->gs, null, 0);
            if(s->hs != null) c->HSSetShader(s->hs, null, 0);
            if(s->ds != null) c->DSSetShader(s->ds, null, 0);
            c->VSSetConstantBuffers1(0, 1, &s->vsFrame, &s->vsFrameFirst, &s->vsFrameCount);
            c->VSSetConstantBuffers1(1, 1, &s->vsBones, &s->vsBonesFirst, &s->vsBonesCount);
            c->PSSetConstantBuffers1(0, 1, &s->psFrame, &s->psFrameFirst, &s->psFrameCount);
            c->PSSetShaderResources(0, 1, &s->image);
            c->PSSetSamplers(0, 1, &s->sampler);
            if(s->predicate != null) c->SetPredication(s->predicate, s->predicateValue);

            for(var i = 0; i < Targets; i++) if(s->targets[i] != 0) ((ID3D11RenderTargetView*)s->targets[i])->Release();
            D3D.Release(ref s->depth); D3D.Release(ref s->depthState); D3D.Release(ref s->blend); D3D.Release(ref s->raster);
            D3D.Release(ref s->layout); D3D.Release(ref s->vertices); D3D.Release(ref s->indices);
            D3D.Release(ref s->vs); D3D.Release(ref s->ps); D3D.Release(ref s->gs); D3D.Release(ref s->hs); D3D.Release(ref s->ds);
            D3D.Release(ref s->vsFrame); D3D.Release(ref s->vsBones); D3D.Release(ref s->psFrame);
            D3D.Release(ref s->image); D3D.Release(ref s->sampler); D3D.Release(ref s->predicate);
        }
    }

    /// <summary>What would get in the way of our drawing: turned off, where it's on.</summary>
    public readonly void ClearInterfering(ID3D11DeviceContext1* c) {
        if(gs != null) c->GSSetShader(null, null, 0);
        if(hs != null) c->HSSetShader(null, null, 0);
        if(ds != null) c->DSSetShader(null, null, 0);
        if(predicate != null) c->SetPredication(null, false);
    }
}

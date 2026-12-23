using TerraFX.Interop.DirectX;

namespace Aftertouch.Render;

/// <summary>
/// Finds the moment in a frame to draw over the finished scene but under the game's UI: right after the pass that puts
/// the scene onto the backbuffer. Fed from a hook on OMSetRenderTargets, which the game calls hundreds of times a frame,
/// so ask <see cref="Wants"/> before anything else there. Not thread-safe.
/// </summary>
public sealed unsafe class ScenePasses {
    private bool sawScene, onBackbuffer, done;

    /// <summary>Whether this call can matter at all. Takes no locks and calls nothing.</summary>
    public bool Wants(uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth) =>
        !done && (onBackbuffer || (sawScene ? count == 1 && depth == null && targets != null : depth != null));

    /// <summary>Notes the targets about to be set. True: the moment is now, before the game's own call goes through.</summary>
    /// <param name="count">As given to OMSetRenderTargets.</param>
    /// <param name="targets">As given to OMSetRenderTargets.</param>
    /// <param name="depth">As given to OMSetRenderTargets.</param>
    /// <param name="sceneDepth">The scene's depth texture.</param>
    /// <param name="backbuffer">The swapchain's buffer.</param>
    public bool Next(uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth, ID3D11Texture2D* sceneDepth, ID3D11Texture2D* backbuffer) {
        if(!Wants(count, targets, depth)) return false;
        if(depth != null && Views((ID3D11View*)depth, sceneDepth)) {
            sawScene = true;
            onBackbuffer = false;
            return false;
        }
        var toBackbuffer = count == 1 && depth == null && targets != null && Views((ID3D11View*)targets[0], backbuffer);
        var left = onBackbuffer && !toBackbuffer;
        onBackbuffer = sawScene && toBackbuffer;
        return left;
    }

    /// <summary>Drawn: nothing more is wanted from this frame.</summary>
    public void Done() => done = true;

    /// <summary>At Present and ResizeBuffers.</summary>
    public void EndFrame() => sawScene = onBackbuffer = done = false;

    private static bool Views(ID3D11View* view, ID3D11Texture2D* texture) {
        if(view == null || texture == null) return false;
        ID3D11Resource* resource = null;
        view->GetResource(&resource);
        if(resource == null) return false;
        resource->Release();
        return resource == (ID3D11Resource*)texture;
    }
}

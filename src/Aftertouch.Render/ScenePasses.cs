using TerraFX.Interop.DirectX;

namespace Aftertouch.Render;

/// <summary>
/// Finds the moment in a frame to draw over the finished scene but under the game's UI. The game puts the scene onto a
/// picture as large as the screen, copies its depth for the UI, draws the UI onto that picture, and only then puts it all
/// on the backbuffer: <see cref="BeforeUi"/> tells the moment of that copy. A frame without one has
/// <see cref="Next"/>: right after the pass that puts the picture onto the backbuffer. Fed from a hook on
/// OMSetRenderTargets, which the game calls hundreds of times a frame, so ask <see cref="Wants"/> before anything else
/// there. Not thread-safe.
/// </summary>
public sealed unsafe class ScenePasses {
    private bool sawScene, onBackbuffer, uiBegun, done;
    // (the nameplates: a pass of their own right after, on the same picture with that depth. following: this frame's looked out for)
    private bool following, waiting, inNames, namesBefore;
    private ID3D11Texture2D* namesOn;
    private ID3D11Resource* namesDepth;

    /// <summary>Whether this call can matter at all. Takes no locks and calls nothing.</summary>
    public bool Wants(uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth) =>
        following || !done && (onBackbuffer || (sawScene ? depth == null ? count == 1 && targets != null : !Colours(count, targets) : depth != null));

    private static bool Colours(uint count, ID3D11RenderTargetView** targets) => count > 0 && targets != null && targets[0] != null;

    /// <summary>Asked before <see cref="Next"/>, at each call. True: the scene is done, on <paramref name="picture"/>, and the UI
    /// comes next - draw onto that, now, before the game's own call goes through. From then on the frame's <see cref="Next"/>
    /// has no moment any more: the UI is in the picture.</summary>
    /// <param name="context">The game's immediate context.</param>
    /// <param name="count">As given to OMSetRenderTargets.</param>
    /// <param name="targets">As given to OMSetRenderTargets.</param>
    /// <param name="depth">As given to OMSetRenderTargets.</param>
    /// <param name="sceneDepth">The scene's depth texture.</param>
    /// <param name="backbuffer">The swapchain's buffer.</param>
    /// <param name="picture">What to draw onto: the game's, bound now, not to be released.</param>
    /// <param name="overNames">Not before the nameplates, but right after them - still under the rest of the UI. Whether there are
    /// any is known from the frame before: without them, the moment is as ever.</param>
    public bool BeforeUi(ID3D11DeviceContext* context, uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth,
        ID3D11Texture2D* sceneDepth, ID3D11Texture2D* backbuffer, out ID3D11Texture2D* picture, bool overNames = false) {
        picture = null;
        if(following) return AfterNames(count, targets, depth, out picture);
        // (only depth, another than the scene's, as large as the screen - and what's been drawn to till now a picture as large, without any)
        if(done || uiBegun || !sawScene || depth == null || Colours(count, targets) || Views((ID3D11View*)depth, sceneDepth)) return false;
        D3D11_TEXTURE2D_DESC screen, desc;
        backbuffer->GetDesc(&screen);
        if(Texture((ID3D11View*)depth, &desc) == null || desc.Width != screen.Width || desc.Height != screen.Height) return false;
        var bound = stackalloc ID3D11RenderTargetView*[2];
        ID3D11DepthStencilView* with = null;
        context->OMGetRenderTargets(2, bound, &with);
        if(bound[0] != null && bound[1] == null && with == null) {
            picture = Texture((ID3D11View*)bound[0], &desc);
            if(picture != null && (desc.Width != screen.Width || desc.Height != screen.Height || desc.SampleDesc.Count != 1 || !Shown(desc.Format))) picture = null;
        }
        // (still bound: they stay without these)
        for(var i = 0; i < 2; i++) if(bound[i] != null) bound[i]->Release();
        if(with != null) with->Release();
        if(picture == null) return false;
        uiBegun = true;
        if(!overNames) return true;
        following = true;
        namesOn = picture;
        ID3D11Resource* copy = null;
        ((ID3D11View*)depth)->GetResource(&copy);
        copy->Release();
        namesDepth = copy;
        waiting = namesBefore;
        if(!waiting) return true;
        picture = null;
        return false;
    }

    private bool AfterNames(uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth, out ID3D11Texture2D* picture) {
        picture = null;
        if(count == 1 && targets != null && Views((ID3D11View*)targets[0], namesOn) && Views((ID3D11View*)depth, (ID3D11Texture2D*)namesDepth)) {
            inNames = true;
            return false;
        }
        if(!inNames) return false;
        following = false;
        if(!waiting || done) return false;
        picture = namesOn;
        return true;
    }

    /// <summary>Colours as the screen has them, not the scene's own light.</summary>
    private static bool Shown(DXGI_FORMAT format) => format is
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM_SRGB or
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB or
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8X8_UNORM or DXGI_FORMAT.DXGI_FORMAT_R10G10B10A2_UNORM;

    /// <summary>Notes the targets about to be set. True: the moment is now, before the game's own call goes through.</summary>
    /// <param name="count">As given to OMSetRenderTargets.</param>
    /// <param name="targets">As given to OMSetRenderTargets.</param>
    /// <param name="depth">As given to OMSetRenderTargets.</param>
    /// <param name="sceneDepth">The scene's depth texture.</param>
    /// <param name="backbuffer">The swapchain's buffer.</param>
    public bool Next(uint count, ID3D11RenderTargetView** targets, ID3D11DepthStencilView* depth, ID3D11Texture2D* sceneDepth, ID3D11Texture2D* backbuffer) {
        if(done || !Wants(count, targets, depth)) return false;
        if(depth != null && Views((ID3D11View*)depth, sceneDepth)) {
            sawScene = true;
            onBackbuffer = false;
            return false;
        }
        var toBackbuffer = count == 1 && depth == null && targets != null && Views((ID3D11View*)targets[0], backbuffer);
        var left = onBackbuffer && !toBackbuffer;
        onBackbuffer = sawScene && toBackbuffer;
        return left && !uiBegun;
    }

    /// <summary>Drawn: nothing more is wanted from this frame.</summary>
    public void Done() => done = true;

    /// <summary>At Present and ResizeBuffers.</summary>
    public void EndFrame() {
        namesBefore = inNames;
        sawScene = onBackbuffer = uiBegun = done = following = waiting = inNames = false;
        namesOn = null;
        namesDepth = null;
    }

    private static ID3D11Texture2D* Texture(ID3D11View* view, D3D11_TEXTURE2D_DESC* desc) {
        ID3D11Resource* resource = null;
        view->GetResource(&resource);
        if(resource == null) return null;
        resource->Release();                                 // (the view keeps it)
        D3D11_RESOURCE_DIMENSION kind;
        resource->GetType(&kind);
        if(kind != D3D11_RESOURCE_DIMENSION.D3D11_RESOURCE_DIMENSION_TEXTURE2D) return null;
        ((ID3D11Texture2D*)resource)->GetDesc(desc);
        return (ID3D11Texture2D*)resource;
    }

    private static bool Views(ID3D11View* view, ID3D11Texture2D* texture) {
        if(view == null || texture == null) return false;
        ID3D11Resource* resource = null;
        view->GetResource(&resource);
        if(resource == null) return false;
        resource->Release();
        return resource == (ID3D11Resource*)texture;
    }
}

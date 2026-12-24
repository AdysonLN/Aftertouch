# Aftertouch

A high-performance C# library for real-time character interactions in [Dalamud](https://github.com/goatcorp/Dalamud) plugins. It was made for [Slappy & Grabby](https://github.com/CandyAppleUwU/SlappyGrabby) and grew out of its code.

It covers three things: reusing memory, spreading work over frames, and drawing into the game's scene. Inverse kinematics, skeletons and contact are not part of it.

> Early days: the API can still change between commits.

## What's in it

**`Aftertouch.dll`** needs nothing but .NET.

| Type | For |
|---|---|
| `Memory.FrameRing<T>` | Arrays used in turn, so last frame's can be read while this frame's is written |
| `Memory.ScratchBuffer<T>` | Working storage that grows when needed and is otherwise reused |
| `Memory.Spares<T>` | Emptied sets, lists and dictionaries, kept to use again |
| `Scheduler.Cadence` | A steady rate whatever the frame rate: 60 Hz stays 60 Hz at 80 FPS |
| `Scheduler.CostPacer` | Expensive work, spaced out by what it has been costing |
| `Scheduler.LatestJob<T>` | One background job at a time, where only the newest result matters |

**`Aftertouch.Render.dll`** needs Direct3D 11.

| Type | For |
|---|---|
| `OverlayRenderer` | Draws a skinned, see-through mesh into the finished scene, hidden by what's in front of it |
| `EffectRenderer` | Draws smoke, small flames, sparks and poured liquid into the finished scene, in one draw |
| `ScreenRenderer` | Draws see-through liquid that bends what's behind it, and a drunk or dizzy look over the whole screen |
| `DepthProbe` | Tells where in the world the scene is under a place on the screen, whether it has collision or not |
| `SkinnedMesh` | A mesh kept on the graphics card, so each pose only sends its bones |
| `ScenePasses` | Finds the moment in a frame after the scene and before the game's UI |

Neither references Dalamud or the game. The plugin finds the device, installs the hooks and passes in what's needed, so everything here can be tested without the game.

## Versions

| | |
|---|---|
| Dalamud | 15.0.4.3 (API 15) |
| .NET | 10; the game runs plugins on 10.0.14 |
| TerraFX.Interop.Windows | 10.0.26100.5, the copy Dalamud brings |

TerraFX has to match Dalamud's, so it is pinned in [Directory.Build.props](Directory.Build.props). It is compiled against but never shipped: a plugin's zip only gains the two Aftertouch files.

## Using it

Add it as a submodule, outside the folder that holds your project file so its sources aren't compiled twice:

```
git submodule add https://github.com/AdysonLN/Aftertouch.git Aftertouch
```

```xml
<ProjectReference Include="..\Aftertouch\src\Aftertouch\Aftertouch.csproj"/>
<ProjectReference Include="..\Aftertouch\src\Aftertouch.Render\Aftertouch.Render.csproj"/>
```

Clone with `--recurse-submodules`, or run `git submodule update --init` afterwards.

### Drawing without a hitch

Making a renderer or a mesh is slow. Do it on a worker thread, and draw once it's there:

```csharp
private readonly LatestJob<OverlayRenderer> making = new(unused => unused.Dispose());
private OverlayRenderer? renderer;

// each frame, until it's there
if(renderer == null && !making.TryTake(out renderer))
    making.TryStart(() => new OverlayRenderer(device));
```

`TryTake` rethrows what went wrong in the job. Catch it and wait a while before trying again.

In the hook on `OMSetRenderTargets`, before calling the original:

```csharp
if(passes.Wants(count, targets, depth)) {
    ID3D11Texture2D* on = null;
    if(!passes.BeforeUi(context, count, targets, depth, sceneDepth, backbuffer, out on)
        && passes.Next(count, targets, depth, sceneDepth, backbuffer)) on = backbuffer;
    if(on != null && renderer.Draw(context, on, sceneDepth, sceneSize, frame)) passes.Done();
}
```

- `BeforeUi` gives the picture the scene is on, before the UI is drawn onto it. `Next` is for frames without that moment.
- `overNames` puts it over the nameplates, still under the rest of the UI.
- `Draw` sets render targets itself, so the hook is called again from inside it. Let those calls straight through.
- Call `passes.EndFrame()` at `Present`.
- Call `passes.EndFrame()` and `renderer.ReleaseTargets()` before `ResizeBuffers`.
- Keep the hooks from running at the same time as each other, or as `Dispose`.
- On unload, wait for running jobs with `LatestJob.Drain`. It also discards a renderer that was made but never taken. If it returns false, the job is still using the device: don't free anything it uses yet.

### Highlights that stay on a hand

`OverlayFrame.AtOnce` shows each pose at once instead of easing into it. Use it for a mesh round something that moves by itself.

`SkinnedMesh.EndFade` makes the mesh a band that fades out toward both ends, such as a highlight round an elbow. Each vertex's `Opacity` is then how far along the band it is, from -1 to 1.

### Smoke, flames and liquid

`EffectRenderer` works like `OverlayRenderer`: make it on a worker, draw at the same moment, call `ReleaseTargets()` before `ResizeBuffers`. Both can draw in one frame. Call `passes.Done()` after the last one.

```csharp
effects.Draw(context, backbuffer, sceneDepth, sceneSize, new EffectFrame {
    Sprites = sprites.AsSpan(0, count),   // the furthest first
    Anchor = anchor, ViewProjection = viewProjection, Time = seconds,
});
```

- Making and moving the sprites is up to the plugin: the renderer only draws where they are now.
- What costs is how much of the screen they cover, not how many there are. `Capacity` doesn't limit that: make smoke smaller, or leave some out, as it gets close to the camera.
- Smoke, pours and drops need a copy of the screen, made once for all of them. A frame with only flames, glow and sparks goes without.
- Bring your own smoke pictures: sixteen of them, four by four, one byte for each pixel, with the smaller sizes after it.
- Take `ViewProjection` from the same frame as the sprites' places, or they trail behind when the camera or the character moves.

### See-through liquid, and a drunk screen

`ScreenRenderer` draws what's made of the finished scene itself. It works like the other two, and has two `Draw` methods:

```csharp
screen.Draw(context, backbuffer, sceneDepth, sceneSize, new LiquidFrame {
    Pieces = pieces.AsSpan(0, count),
    Anchor = anchor, ViewProjection = viewProjection, Time = seconds,
});
screen.Draw(context, backbuffer, sceneDepth, sceneSize, new MoodFrame {
    Drunk = 0.6f, High = 0f, Time = secondsSinceItBegan,
    Focus = metresToWhatIsLookedAt, Near = whereThatIs, ViewProjection = viewProjection,
});
```

- Make the pieces with `LiquidPiece.Stream`, `Drop` and `Landing`. A stream is a chain of lengths, each from one bit of it to the next. Its ripples go by when each bit left the lip, so they fall with it.
- Draw the mood last: everything drawn before it sways with it.
- The mouse has to go where the picture went. Send its place on the screen through `MoodFrame.Source` before looking for what's under it.
- `MoodFrame.Calm` leaves out the moving about, for those it makes sick. Give players that choice.
- Each draw copies the screen once. The mood does so twice while there are trails.
- `EffectRenderer`'s pours are simpler and cheaper. They're enough further off.

### What's under the mouse

`DepthProbe` reads a small patch of the scene's depth, without waiting for the graphics card. Ask and read at the moment the renderers draw:

```csharp
if(probe.Read(context) is { } patch) seen = patch;   // asked a few frames ago
probe.Ask(context, sceneDepth, sceneSize, screenSize, mouse, radius, characterPosition, viewProjection);
```

- `patch[x, y]` is a place in the world, or null for the sky and off the screen.
- Stop asking for half a second, and answers still on their way are dropped: they'd be from before the pause.
- It finds what's drawn: that includes characters. See-through things such as glass usually leave no depth, so it finds what's behind them.

## Building and testing

Needs Windows and the .NET 10 SDK, not the game.

```
dotnet test
.\bench\Run.ps1
```

The renderer's tests run on WARP, Windows' software Direct3D. After changing a `.hlsl` file, run `src\Aftertouch.Render\Shaders\Compile.ps1` and commit the compiled shaders with it.

## Contributing

`main` only changes through pull requests. Fork the repository, make your change on a branch of your fork, and open a pull request from there.

- Run `dotnet test` before opening it. A fix comes with a test that fails without it.
- For anything about speed, include `bench\Run.ps1` before and after, with your processor and graphics card.
- Keep game pointers, Dalamud services and player data out of the library and its tests.

The rules GitHub enforces for this are in [.github/rulesets](.github/rulesets).

## License

[GPL-3.0](LICENSE). Parts come from Slappy & Grabby, by CandyApple and contributors, under the same license.

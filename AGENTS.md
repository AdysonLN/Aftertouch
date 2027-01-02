# For coding agents (and people) who change this repository

This library draws inside the game's own frame, on the game's own thread. A mistake here is rarely an error message. It's a stutter, a picture that stays wrong for the rest of the frame, or a crash of the game. **Your job is the change you were asked for, with the frame as fast and the game's state as untouched as you found them.**

If the person you work for asks for something that would break a rule below, say so first, name the rule, and propose a way that keeps it. Don't break it silently, and don't switch a check off.

## Before you write anything

1. Read the [README](README.md): what each type is for, and how a plugin uses it.
2. Turn on the check before each commit, once for each clone: `git config core.hooksPath .githooks`
3. Look for what you need in the table below. Most of it is there already.
4. Say in a line or two, before the first edit, which file will own the change and what you reuse.

| You need | It's in |
|---|---|
| Arrays, scratch storage and collections used again | `src/Aftertouch/Memory` |
| A steady rate, spacing of costly work, one background job | `src/Aftertouch/Scheduler` |
| Shaders, buffers, samplers, blend and depth states, a rehearsal | `D3D.cs` |
| The game's context state taken and put back | `SavedState.cs`, `SavedTextures.cs` |
| Views of the backbuffer and the scene's depth, kept between frames | `GameViews.cs` |
| A copy of the screen and its smaller sizes | `PictureCopy.cs` |
| Distance from depth, the camera's axes, rays | `Projection.cs` |
| The moment in the frame to draw at | `ScenePasses.cs` |
| A device to test on, and a game's state to test against | `bench/Aftertouch.Bench/World.cs`, `tests/Aftertouch.Tests/GameState.cs` |

Files without a folder are in `src/Aftertouch.Render`.

## What belongs here

Reusing memory, spreading work over frames, and drawing with Direct3D 11. Nothing else. How a body reaches, bends or touches belongs in APE. What a player sees in a menu, hooks, settings and sounds belong in the plugin.

`Aftertouch.dll` needs nothing but .NET. Keep it that way.

## Never

- **Never reference Dalamud or the game,** and never let game pointers or player data into the library or its tests. The plugin passes in what's needed.
- **Never allocate, wait or make a Direct3D object in `Draw`.** Everything is made in the constructor, which runs on a worker, and rehearsed there. The exceptions are made once and kept: textures that depend on the screen's size, views of the game's textures, and a form `FireRenderer` hasn't seen before.
- **Never leave the context changed.** Whatever you bind has to be saved and put back. If you use a slot that nothing used before, save it and add it to `GameState`, in both `Set` and `Read`. Otherwise no test will notice.
- **Never write the screen's alpha.** The game goes on with that picture.
- **Never copy the screen for something that doesn't read it.** With all its smaller sizes, the copy is most of what a small effect costs.
- **Never hold the game's textures past `ReleaseTargets`.** Resizing the game's window fails while anything does.
- **Never assume there is a scene depth, which way it runs, or that it's as large as the screen.** Use `Projection.TryDistance` and `GameViews.TexelsPerPixel`.
- **Never reorder, resize or retype the fields of `EffectSprite`, `FireBurst`, `FireGlare` or `SkinVertex`, and never renumber `EffectKind` or `FireKind`.** Slappy & Grabby casts its own structs to these. Nothing fails to compile: it just draws nonsense. If it has to be, both repositories change together.
- **Never change one side of a pair.** A struct and its `cbuffer` have the same layout. `MoodFrame.Source` does the same sums as `MoodWarp` in `Mood.hlsl`. A `.hlsl` is committed with the `.cso` that `Compile.ps1` makes of it.
- **Never change the version of .NET or TerraFX** except to follow Dalamud. TerraFX is compiled against and never shipped.
- **Never make a check pass by loosening it.** No higher number in `PerformanceTests`, no wider tolerance, no `--no-verify`, because something failed. Find out what got slower or changed.
- **Never rewrite what works on the way.** No renaming, reformatting or moving outside the task. Mention what you noticed.

## Always

- **A fix comes with a test that fails without it.** Take the fix out once and watch it fail.
- **Write the comment that explains why,** where the code can't show it. Keep such comments when you move code.
- **Change the README with the code.** A new public type goes into its table, and a new obligation for the plugin into the section about it.
- **Keep the public types working.** The plugin builds against them. If one has to change, say so in the pull request.

## A new effect

1. If it's drawn like one that exists, make it a new kind or a new field at the end of the enum or frame, not a new renderer.
2. In `EffectRenderer`, decide in `TakesLight` whether the new kind needs the screen's copy.
3. Put it into `Rehearse`, so the first real frame has nothing left to compile.
4. Test that it's seen, that something in front hides it, that the context is left as it was, and that everything is let go of when disposed. The tests of the other renderers show how.
5. Add it to `Stage.Draw` and `Limits` in `PerformanceTests`, with a limit about 1.4 times what it measures.
6. Measure it on a real graphics card as well, at 1440p and 4K.

## Before you say it's done

```
dotnet test                     everything, about 20 seconds. The hook runs it before each commit
.\bench\Run.ps1                 before and after, for anything about the overlay's speed
```

Then read your own diff once with these questions:

1. Does every changed line belong to the task?
2. Is there now a second way to do something that had one?
3. What happens with no scene depth, at half the render resolution, after a resize, and when the plugin is turned off half way?
4. What does it cost when there's nothing to see?

Report honestly: which tests ran and how they ended, and what was measured on WARP, on a real card (which one), or seen in the game. The tests run on software Direct3D, so they can't tell how it looks or what it costs in the game.

## If a limit really has to rise

It's the exception, and a person decides. Change it in the same commit as what costs more, and say in the message what it cost before, what it costs now, and why that's worth it.

## Branches

`main` only changes through pull requests that are up to date and pass their tests. Merge with a merge commit, not a squash: Slappy & Grabby points at commits of this repository by their hash, and a squash leaves those out of `main`. Before deleting a branch, check that the commit the plugin uses is in `main`.

# Contributing

`main` only changes through pull requests. Fork the repository, make your change on a branch of your fork, and open a pull request from there.

## Set up

You need Windows and the .NET 10 SDK, not the game.

1. `git config core.hooksPath .githooks` turns on the check before each commit. It builds and tests exactly what's being committed.
2. `dotnet test` shows what passed before you began.

**If you work with a coding agent,** let it read [AGENTS.md](AGENTS.md) first. Most do that by themselves. The rules in it hold for people too. You answer for what it writes, so read the diff.

## A pull request

- One subject.
- A fix comes with a test that fails without it.
- For anything about speed, include measurements from before and after, with your processor and graphics card. `bench\Run.ps1` does that for the overlay.
- Keep game pointers, Dalamud services and player data out of the library and its tests.
- It can only be merged once its tests pass and it has everything that's on `main`. If `main` has moved on, press *Update branch*.
- It's merged with a merge commit, not a squash. Slappy & Grabby points at commits here by their hash.

The rules GitHub enforces for this are in [.github/rulesets](.github/rulesets).

## Bugs

Describe what you did, what you saw and what you expected, with your graphics card, the game's resolution and whether it's upscaled (DLSS, FSR).

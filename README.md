# NoBarrelShadow

Tarkov draws a fake shadow of your gun barrel inside every flashlight beam. This mod deletes it — for you, the AI, and whatever's lying on the floor.

Shadows from flashlights would always block enemies and cause issues focusing them in your sight.

## What it does

- Kills the barrel shadow on every weapon light, including AI guns and dropped weapons (no more shadows bleeding through walls)
- Per-light range and intensity sliders in F12 — every flashlight in the game gets its own pair
- Includes names for 14 vanilla flashlights and detects compatible lights added by content packs
- Meets a light it doesn't recognize? It learns the item's real name the first time you're in a raid with it, and files it under that from then on

## For mod authors

There's a small API to register your lights under their proper names instead of letting the codename guesser have a go:

```csharp
NoBarrelShadowAPI.RegisterLight(templateId, displayName);
```

Call it from your plugin's `Awake()` — load order doesn't matter.

## Install

Version 3.0.0 accepts **SPT 5.0.x** with its bundled BepInEx 6 IL2CPP loader. It was built against SPT 5.0.1. Use the 2.x releases for SPT 4.1.x.

1. Close the game and remove any older copy of NoBarrelShadow.dll.
2. Extract the release ZIP into the SPT root, alongside EscapeFromTarkov.exe. Keep NoBarrelShadow.dll and light_names.json together in `BepInEx/plugins/NoBarrelShadow/`.
3. Launch SPT and open F12 to adjust your lights. Set both multipliers to 1 for stock range and intensity.

## Build

From the repository root with the .NET 10 SDK installed, run `dotnet build NoBarrelShadow -c Release`. The build restores compile-only references from the [SPT package feed](https://github.com/SP-Tushonka/modules/tree/5.0.1) and writes the install ZIP to `NoBarrelShadow/bin/Release/`. A local game installation is optional.

Something broken? [Issues](../../issues) or the mod page comments. [CHANGELOG.md](CHANGELOG.md) for history.

# Changelog

All notable changes to NoBarrelShadow are documented here. Format follows [Keep a Changelog](https://keepachangelog.com/); versions follow [SemVer](https://semver.org/).

## [Unreleased]

## [3.0.0] - 2026-12-30
### Changed
- The plugin now accepts SPT 5.0.x patch releases through the `~5.0.0` dependency range.
- Ported the client plugin to SPT 5.0.1, .NET 10 and BepInEx 6 IL2CPP. SPT 4.x requires an older release.
- Added the vanilla M600U label and excluded the laser/IR-only NGAL from flashlight sliders.

### Fixed
- Apply shadow removal to non-player lights, including the separate observed-player beam update. Keep range and intensity adjustments local to the player.
- Track lights at initialization so slider changes can take effect before the first toggle.

## [2.0.1] - 2026-08-25
### Fixed
- Lights whose name contains brackets now get their sliders. BepInEx will not accept `[` or `]` in a
  config key, so any light from a content pack — every WTT ContentBackport light is named
  `[WTT ContentBackport] (...)` — was skipped with a warning and had no range or intensity control at
  all. The name is cleaned for the key only and still reads in full in the setting's description.

## [2.0.0] - 2026-08-01
### Added
- Range and intensity sliders now take effect as you drag them. Previously the new value sat unused until the light happened to be toggled off and on, which made tuning them guesswork.
### Changed
- Now targets SPT 4.1.0 — requires SPT 4.1.x and will not load on 4.0.x
- Rebuilt against the deobfuscated 4.1 client assemblies

## [1.1.0] - 2026-07-06
### Added
- Per-light F12 sliders — fine-tune range and intensity of every flashlight individually
- Native support for every vanilla flashlight plus all WTT ContentBackport lights, no setup needed
- Learns the real name of unrecognized native lights the first time they're seen in raid, saved permanently
- Public API for other mod authors to hook their own lights into the slider system

## [1.0.1] - 2026-07-01
### Fixed
- AI flashlights and dropped guns with lights on no longer cast shadows through walls and geometry
### Added
- Debug logging toggle in F12 settings (for bug reporting)
### Known issues
- MP7A1/MP7A2: switching the flashlight to a different rail mid-raid makes the shadow reappear — toggle the light off and on to fix

## [1.0.0] - 2026-06-27
### Added
- Initial release — removes flashlight barrel shadows on all tactical devices

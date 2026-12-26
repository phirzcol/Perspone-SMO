# Perspone-SMO — Version 1.0

Standalone Player Engine & Game Launcher for **Perspone-SMO** (runs `sprawl_isle.papp` directly with native PC speedups, borderless Fullscreen, automatic World Server detection/startup, and the full Perspone opening & storyline).

## Features
- **Perspone Fantasy Opening Slides** (pure fantasy intro sequence — skips the modern sleeping slide)
- **Title Screen & Character Creation**: Continue saved adventure or start a New Game (Hero Name, Body 1 Male / Body 2 Female, 7 Classes, 8 Starting Cities)
- **Automatic Persistent World Server**: Checks for an active server on launch — joins automatically if found, or starts the local server silently if none is running
- **The Shattered Aether Crown (Main Storyline + Big Bad)**: Gather all 7 Seals across the Archipelago, Vampire Mire, and Continent to unlock **Malakor, The Hollow Sovereign** at Aether Coast (defeating Malakor resets the cycle so you can play through again!)
- **6 Remote Themed Radial Dungeons**: Caves, grottos, and ruined castles tucked in remote regions with dedicated bosses and rewards
- **Top-Center Compass & Goal Choice Page (`[G]`)**: Track the Main Storyline or any Radial Dungeon with automatic cross-map routing
- **PC Speedups & Borderless Fullscreen**: Direct Win32 `StretchDIBits` rendering, unrolled RGB565 conversion, high-priority worker threads, and `F11` / `Alt+Enter` / Settings Fullscreen toggle

## Play with a Raspberry Pi AI Companion
Want to host an always-on World Server or play alongside **Pi-Winter / Tessa / Nuro / Mute** on a Raspberry Pi? See **[`PI_AI_SETUP.md`](PI_AI_SETUP.md)** for zero-dependency setup steps, download commands, optional local LLM integration, and `systemd` auto-start.

## Build & Run
```bat
build_perspone_smo.bat
PersponeSmo.exe
```

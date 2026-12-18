# Obra Dinn VR

An unofficial PC VR mod for **Return of the Obra Dinn**. Explore the ship and its memories in same-frame stereo with six degrees of head tracking. Both eyes see the same moment in the game. The mod keeps the one-bit artwork and anchors the shading dots to the world as you turn your head.

**[Download Obra Dinn VR for Windows](https://github.com/farmerarmor/ObraDinnVR/releases/download/v0.1.0/ObraDinnVR-0.1.0-Windows.zip)** · [Release notes and checksum](https://github.com/farmerarmor/ObraDinnVR/releases/tag/v0.1.0)

## What you need

- A copy of the supported **Windows 1.2.122** build. The launcher checks the game files before copying them. Some store versions and modified installations may differ. The exact fingerprints are in `scripts/Game.ps1`.
- 64-bit Windows 10 or 11, a Direct3D 11 GPU, and a working 64-bit OpenXR runtime for your headset. The headset test used the Oculus PC runtime.
- .NET Framework 4.8 and the Microsoft Visual C++ 2015–2022 runtimes for both x86 and x64.
- A keyboard and mouse or gamepad, plus about 2.1 GB of free space. VR motion controllers are unsupported.

## Play

1. Download the **Windows ZIP** above and extract the whole folder to a writable location outside your game install. The GitHub source archive requires a build.
2. Connect your headset and start your usual PC VR runtime.
3. Double-click **Launch Obra Dinn VR.cmd**. On the first run, paste the path to the folder containing `ObraDinn.exe` and press Enter. You can also drag that EXE into the prompt.
4. Let the launcher make a separate VR copy. The title menu opens on a panel. Select **Begin** and a profile. Stereo begins in the 3D world.
5. Keep the game window focused. Face forward and press **F6** to recenter. Use the normal in-game quit command to leave.

Setup runs locally. The mod keeps the original installation intact. On first setup it copies any desktop profiles it finds into `saves\play`. **VR and desktop progress are separate from then on.** Back up that folder before moving or removing the mod.

## Controls

| Input | Effect |
| --- | --- |
| Headset | Look at objects to aim. Turn and lean to inspect the scene. |
| Keyboard and mouse or gamepad | Use the game's normal movement, turn, zoom, interaction and book controls. Walking follows your character's heading. |
| F4 | Compare world-anchored shading dots with the original screen pattern. |
| F5 | Compare smooth walking with the game's 60 Hz movement steps. |
| F6 | Center your head position and heading. Bring an open panel back in front of you. |
| F7 | Toggle the stereo fixes for button prompts, markers and water reflections. |
| F8 | Switch between stereo and a flat comparison view. |
| F9 | Save both eyes or the current panel and a frame report under `logs\captures`. Expect a short pause. |

World shading, smooth walking and the stereo fixes start enabled. The book, menus and full-screen dialogue use a panel anchored in space. The desktop mirror shows a crop of the left eye. Artificial walk and wave bob are disabled.

## Resolution and troubleshooting

The default is 100% of the resolution recommended by your OpenXR runtime. For a lighter GPU load, close the game and run the following in PowerShell from the extracted folder.

```powershell
& '.\Launch Obra Dinn VR.cmd' -Percent 75
```

The percentage applies to each eye dimension and accepts 40 through 125. Shading dots keep roughly the same apparent size across resolutions. Very fine details can still shimmer.

- **Blank headset** — Check that the headset is awake and your preferred 64-bit OpenXR runtime is active. Launch through the CMD file. The 32-bit game talks to a 64-bit OpenXR companion that starts and exits automatically.
- **Unsupported file** — Check the selected game folder and original game version. The launcher stops if any of the five required fingerprints differ.
- **Repair** — Close the game, rename the mod's `run` folder, and launch again. Keep `saves\play` in place to preserve VR progress.
- **Report a problem** — [Open an issue](https://github.com/farmerarmor/ObraDinnVR/issues) with your headset, runtime, game version and what happened. Relevant logs are `logs\DinnVR.log`, `logs\OpenXR.log` and `logs\Transport.log`. Review captures for spoilers and remove personal information from logs before sharing.
- **Uninstall** — Back up VR saves, close the game and remove the extracted mod folder. Launch the original desktop game as usual.

## Build from source

The Windows release includes the runtime and setup tool. Developers need Visual Studio 2022 with the x86 and x64 C++ toolchains, a Windows SDK with FXC, CMake 3.25+, .NET SDK 8, the .NET Framework 4.8 targeting pack and the original game. Run these commands from the repository root in Windows PowerShell.

```powershell
$game = Read-Host 'Folder containing ObraDinn.exe'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build.ps1 -GamePath $game
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Launch.ps1 -GamePath $game -StageOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Package.ps1
```

The build downloads and verifies the pinned OpenXR SDK and Mono.Cecil archives. The staging check generates a local copy of the game and verifies the patched assembly and shader hashes. The packaging script reads an explicit list of mod files and writes a Windows ZIP and SHA-256 checksum under `dist`. Keep your local game copy and generated game files private.

### Build from source on macOS (Metal + OpenXR)

Requires Xcode command-line tools, CMake 3.25+, Mono (`mcs`/`mono`), the unmodified macOS **1.2.122** `ObraDinn.app`, and a working `x86_64` macOS OpenXR runtime (such as Monado via Threshold XR).

```bash
./scripts/macOS-Build.sh "/path/to/ObraDinn.app"
./scripts/macOS-Launch.sh --game "/path/to/ObraDinn.app" --stage-only
./scripts/macOS-Launch.sh
```

See [third-party notices](THIRD_PARTY.md) for dependency sources and licenses. This project is independent of the game's developer.

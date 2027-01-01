# Utopia on Windows

*Utopia: The Creation of a Nation* (Gremlin Graphics), the DOS version, running on Windows 11 with a
full-window map, smoothed graphics, zoom, modern unit control, new effects, and the Amiga version's
sound and music.

**No game files are included.** You need your own copy of the game. See [Download](#download).

## How the conversion works

The aim is to turn the whole game into C# that can be read, changed and improved, a part at a time.

It is not finished. The original game program still does the simulation, running on a small built-in
8086 processor, and the parts around it have been replaced with C#:

| Part | Now |
|---|---|
| Launcher | C# |
| Map drawing | C#, drawn from the game's own tiles and map data |
| Screen layout and panels | C#, built from the game's own artwork |
| Unit control | C# |
| Music and sound effects | C#: Amiga, or General MIDI (Roland style). No AdLib or PC speaker |
| Data decompression | C# |
| Intro and game rules | Original code, emulated |
| DOS, BIOS, mouse, VGA | Emulated, until the original code is gone |

No DOSBox or other emulator is needed. Technical details of the game's data and code are in
[NOTES.md](NOTES.md).

## Features

**Display**
- The map fills the window at any size, including HD and full screen.
- ScaleFX smoothing with antialiasing.
- Zoom from 25% to 400% with the wheel or the − and + buttons, out to the whole map.
- The date, money, quality of life, radar, icons and message line sit over the map.
- Original screens are shown with square pixels, not stretched.

**Map tools** (buttons under the icons)
- **ORE**: found ore deposits, marked brown.
- **FL**: found fuel deposits, marked black.
- **Range**: greys out ground outside your radar cover.
- **Power**: tints the ground where you can build, with electric arcs between flux pods.

**Playing**
- Drag a box round tanks and aircraft, then right click to move or attack. Number groups.
- Scroll at the window edges, by dragging, with the arrow keys or the game's own arrow buttons.
- The building under the cursor shows through the selection square.
- − and + buttons on money and quantity boxes (hold to change faster), or type the number.
  Clickable values are highlighted.
- Two speeds: fast (movement and scrolling at 30 frames a second) and original (15).
  Building animations run at 15 in both.
- Optional unlimited money, for testing.

**Effects**
- Weapon fire, impacts and explosions.
- Dust and smoke where a building goes up.
- Transporter effect for new units and tank teleports.
- Glowing lamps and crystals, engine glow on aircraft.

**Sound**
- The Amiga music and effects, with optional reverb (on by default), or General MIDI.
- The Amiga title tune on the intro.
- The chosen tune repeats, or the three in-game tunes can play in turn.

## Download

The easy way: nothing to install or build.

1. Get `Utopia-windows-x64.zip` from the [latest release](https://github.com/DannyFraxle/utopia-windows/releases/latest).
2. Unzip it somewhere you can write to, such as your Documents folder. You get a folder called `Utopia`.
3. Copy your DOS game into a folder called `pc dos` inside it (see step 3 below), and optionally the
   Amiga disk into `amiga whdload` (step 4).
4. Double click `Utopia.exe`. The program is not signed, so if Windows warns you, choose **More info**,
   then **Run anyway**.

## Setup

To build it yourself instead:

### 1. Install the .NET 9 SDK

In PowerShell:

```powershell
winget install Microsoft.DotNet.SDK.9
```

Then close PowerShell and open it again.

### 2. Get the code

With [Git](https://git-scm.com/download/win) installed:

```powershell
git clone https://github.com/DannyFraxle/utopia-windows.git
```

Or use **Code > Download ZIP** on the GitHub page and unzip it.

### 3. Add your DOS game files

Make a folder called `pc dos` inside the project folder and copy the whole installed DOS game into it,
including its `scenario` folder. The file `u.mdg` must be directly inside `pc dos`.

### 4. Add the Amiga disk (optional, for Amiga sound)

Make a folder called `amiga whdload` inside the project folder and copy in the first game disk image,
named `Disk.1`. Without it the game uses General MIDI sound.

The folders should look like this:

```
utopia-windows\
    pc dos\
        u.mdg
        i.mdg
        ...
        scenario\
    amiga whdload\
        Disk.1
    port\
    README.md
```

### 5. Build

In PowerShell, go into the project folder:

```powershell
cd utopia-windows
```

Then build:

```powershell
dotnet publish port/Utopia.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:OutputType=WinExe -p:DebugType=none -o build
```

### 6. Play

Double click `build\Utopia.exe`. Click or press Space to get through the intro.

Keep the exe somewhere inside the project folder, because it looks upwards for `pc dos`. To have it on
the desktop, make a shortcut rather than moving it. Anything the game saves goes into a `save` folder.

For another language, start it with `--language french`, `german` or `italian` (not tested).

## Controls

### Mouse

| Action | Effect |
|---|---|
| Left click | Select or place, as in the original |
| Left drag | Box select units |
| Right click | With units selected: move or attack. Otherwise the game's right click |
| Shift + right click | Aircraft hover |
| Right or middle drag | Move the map |
| Wheel | Zoom |
| Ctrl + middle click | Show the whole map |

To build: click the house icon, pick a building, click the square button, then click the ground.

### Keys

| Key | Effect |
|---|---|
| F3 | Speed: fast or original |
| F4 | Unlimited money on or off |
| F5 | Amiga music reverb |
| F6 | One tune repeating, or tunes in turn |
| F7 | Effects on or off |
| F8 | Smoothing on or off |
| F9 | Original game screen or full map |
| F10 | Amiga or General MIDI sound |
| F11 | Full screen |
| Arrow keys | Move the map |
| Ctrl + 1 to 9 | Store the selected units as a group |
| 1 to 9 | Recall a group |
| S | Stop selected units |
| Esc | Clear the selection |

## Known limits

- Saving and loading your own games has not been tested.
- The pairing of the game's sound effects with the Amiga ones is a best guess, as is the choice of
  General MIDI instruments. Change them in `port/amiga-effects.txt` and `port/gs-instruments.txt`.
- The original code still runs the game rules, so those cannot be edited as C# yet.

## Credits

Utopia is by Gremlin Graphics and its authors; this project is not connected with them.
ScaleFX is by Sp00kyFox, under the MIT licence (see `port/Scaling/ScaleFx.cs`).

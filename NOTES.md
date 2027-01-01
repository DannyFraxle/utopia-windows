# Utopia (DOS) on Windows 11: working notes

## Goal
Run the DOS game natively on Windows 11 with a larger playfield, ScaleFX, zoom, the Amiga
version's digital sound, and anything else that version does better.

## Approach
Keep the original game logic and load the original data files from `pc dos/` at run time.
Run the DOS program's code in a small built-in 8086 core, and replace only the playfield
drawing, mouse mapping and audio with native code. The larger view then does not require
rewriting the simulation. No game data is copied into the source tree.

## Files
- `utopia.exe`: small launcher; runs `i.mdg` (intro) then `u.mdg` (game).
- `u.mdg`, `i.mdg`: EXEPACK-compressed MZ programs. `tools/unexepack.py` unpacks them.
- `*.egg` / `*.vgg`: EGA / VGA graphics. `*.gnd`: other packed data.
  `tools/gremlin_unpack.py` decompresses them (routine at 1ffe:0aec in `u.mdg`).
  `italian.gnd` and `utopsave.dir` fail: possibly stored uncompressed (not checked).
- `*.drv`: AdLib, MT-32 and PC speaker sound drivers.
- Decompiled output: `analysis/u_exe.c` (366 functions), `analysis/i_exe.c` (38).
  Some code reached through jump tables may still be missing.

## The rewrite (`port/`)
Goal: the whole game as readable C# that can be changed and improved, with no DOS code left, loading
graphics, levels and music from the user's own files. Sound options: GS or Amiga only.

Method: the original runs on a built-in 8086 core; parts are replaced by C# one at a time and checked
against the original. The core goes when nothing is left on it.

| Part | State |
|---|---|
| Launcher (`utopia.exe`) | C#: `Launcher.cs` |
| Roland sound driver (`mt32.drv`) | C#: `Sound/MusicPlayer.cs`, output through `Sound/GsSynth.cs` |
| Decompressor | C#: `GameData.cs` (the game still also runs its own) |
| Intro (`i.mdg`), game (`u.mdg`) | original code, emulated |
| DOS, BIOS, mouse, VGA | emulation (`Dos.cs`, `Machine.cs`, `Vga.cs`), temporary |
| Amiga music and effects | C#: `Sound/ModPlayer.cs`, `Sound/AmigaSound.cs` (the default; `--sound gs` or F10 for GS) |

    dotnet run -c Release --project port                      # play (add: -- --language french)
    dotnet run -c Release --project port -- --verify-music    # C# player against the original driver

`--verify-music` compares MIDI output byte for byte for all 14 tunes and effects (passing).
Instrument choices are in `port/gs-instruments.txt` (guessed from names, not yet judged by ear).

The mouse wheel zooms, Ctrl + middle click resets, F11 is full screen. Anything the game writes goes to `save/`.
Headless testing: `Utopia.exe --script "run 5; key 57 32; click 175 37; shot name" OUTDIR`.
Saving and loading are untested.
The game keeps its cursor at DS:6590 (x) and DS:6592 (y).

## Amiga disks
`Disk.1` and `Disk.2` are raw images; many blocks are packed with the same compression as the DOS files.
All offsets below are in `Disk.1` and are read at run time by `Sound/AmigaData.cs`.
- Tunes (ProTracker "M.K." modules), in game order 1-4: 95A00, B3600, C3000, 78600.
- Effect samples (packed): 6DC00. Table of six effects: 29C90 (12 bytes each: address, length in
  words, period, volume, frames). Beep waveform: 29CDE.
- Main program: uncompressed from 287FE (its address 0).

`--render-amiga <folder>` writes the tunes and effects as WAV files.
Not checked against the Amiga's own replay routine. The pairing of the game's ten effects with the
six Amiga ones (`port/amiga-effects.txt`) is a guess.

## Palette
`tools/extract_png.py` with offset 0x1fef7 into the unpacked `u.exe` gives a recognisable
main screen. The offset is a guess and the colours are unconfirmed.

## Wanted features (from the owner, 2027-01-01)
1. Display
   - Option to run at HD screen sizes.
   - Sprites and UI scaled with ScaleFX plus antialiasing.
   - The map fills the view.
   - Zoom all the way out to see the whole map.
2. Unit control: replace the tank and aircraft controls with a modern system: drag a box to select a
   group, then point and click to give orders.
3. Effects: pixel shaders for weapons, explosions, some map and building elements, and technology
   such as transporters.

## Map drawing (C#, port/Map/)

- F9 in the game window: full map. Wheel zooms out to the whole map, drag moves, Ctrl+middle shows all, Esc/F9 back.
  The game still draws its own screen and handles all play; this view only looks.
- Map: 102 x 77 cells of 2 bytes at ds:B9DA (ds = 0142), row = 204 bytes, outer ring is border.
  Tile = (word - 1) & 3FF. The game's 8x8 view: pointer at ds:FD82.
- Tiles 0-94: segment 288D (tileres.vgg). Tiles 95-160: segment 32FD (hdr*.dat table + tile*.vgg).
  8-byte entry: palette base, -, height-1, -, data offset. 32 px wide, 4 bits a pixel, bottom row first.
- Screen placing: x = 16 (column - row), y = 8 (column + row). Draw far to near.
- Original code: VGA tile routine 21C1, view loop 2180, backdrop copy 09CD (segment 7480 to 5994), flip 7E56,
  list builder F60E, unit drawing DBAB, unit blit F004, set view 95B7.
- View position: words ds:2CE9 (column, 0-92) and ds:2CEB (row, 0-67); the view shows from one cell further on.
  Left click on the full map writes them and returns to the game; right click writes them and stays.
- Movers (port/Map/MovingThings.cs): records of type, column, row, dx, dy, direction. Lists (start, slots, size):
  668C 30x26, 6998 60x26, 6FB0 40x24, 7370 99x24, 659B 30x8, single 2CB9 and 2CAD, squadron markers 2D29 8x10.
- Unit pictures: type table ds:1681, 34 bytes a type; segment 391F (types 1-21) or 42BE (22 up), same
  layout as tiles with colours 0-15.
- Check: script command `checkmap` redraws the game's view and compares it at the end of a frame. Only the
  top rows differ, where the game writes text and flags over the map. `poke` can plant test units (also set
  the list's count at ds:2B23/25/29/2B). `wholemap`, `mapview`, `mapclick` test the full map.
- Not drawn: the selection cursor, and the blink some units have.

## ScaleFX (port/Scaling/)

- ScaleFx.cs is Sp00kyFox's filter (MIT, notice kept in the file) ported from the libretro slang shaders,
  default settings, on the processor. 3x; only copies colours already in the picture.
- Game screen: redone when a frame changes (about 6 ms). Full map: 256-pixel squares, done as they come
  into sight, 8 per repaint, and again only when their part of the map changes; used from zoom 1.5 up.
- F8 switches smoothing off and on. `smoothshot <name>` saves the smoothed screen.

## Unit control (port/Map/Units.cs, Commander.cs)

- On the F9 map: left drag box selects, right click orders (Shift: craft hover), S stops, Ctrl+1-9 / 1-9 groups,
  double click goes back to the game there. Selected units show a ring and a line to where they are going.
- Own units: tanks (types 9, 10) in the 7370 list, craft (types 11-16) in 6FB0. Fields: 1-2 cell, 9 state,
  11-12 destination, 14-15 fuel, 16 height.
- Tank move writes 11-12 and sets 16-18 to FF, as the game's own group order does. Stop: 11 = FF, 3,4,6,7 = 0.
- Craft orders call the game's routines through GameCall: E0FF (SI record, BX 2 land / 3 hover), E09F land.
  They wait for the main loop (1120:0083), so they fail while a game menu is open.
- Test: script commands `spawn <type> <column> <row>`, `units`, `move`, `stop`, `selectshot`. Spawned craft
  have no fuel: poke it at record + 14.
- Combat is the game's own: each armed unit shoots any enemy within 3 cells (spiral table ds:15AE; tank damage
  ds:2D8B, craft damage ds:2D8C + class at record + 13; 0 = unarmed). Hit points are record + 8.
- Enemies: 668C (air, 30 x 26) and 6998 (ground, 60 x 26). Occupancy bytes ds:9BF8 + row*102 + column:
  1 ground alien, 2 air alien, 4 own tank, 8 own craft.
- Attack order (Commander.Update, 4 times a second): keep attackers within 2 cells of the target until its
  record empties. Test: script `alien <type> <column> <row> <hp>`, `attack <seconds>`, `attackclick`.

## Map effects (port/Effects/)

- Per-pixel effects on the processor, added over the finished F9 picture; F7 switches them off. About 30 a second.
- MapEffects.cs says what happens and when; Shaders.cs draws it. Change colours and sizes there.
- Shots: Machine.Shot fires at 1120:40EA/411C/41CF/4207 (DI attacker, BP target, ds:FD74 damage) gives bolts,
  impacts, and an explosion when the hit kills. New units, buildings: transporter.
- Always there: lamps (yellow pixels of buildings), crystals (pink), engines of flying craft.
- The game's own screen has no effects. Test: `fxshot <name> <zoom>`, `fight <seconds> [picture]`.

- Tank Teleport (Effects/Teleports.cs): Machine.Teleported fires at 1120:15C7 (DI tank, ds:FD76 marker), the
  game having found the marker free. Drawn on the game's screen (GameScreenEffects.cs, the 256x159 map window)
  and on the full map. The player still does it the game's way: tank on a Teleport station, then pick a marker.
  Test: `teleport <column> <row> <picture>` runs the game's jump on the first tank.

## Build to run

`build\Utopia.exe`, made from port\ with
`dotnet publish Utopia.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:OutputType=WinExe -p:DebugType=none -o ../build`
It needs the .NET desktop runtime (9 or later) and must stay under the folder holding "pc dos".

## Main view: full map with the game's panels (port/Ui/)

- Hud.cs cuts date, money, QOL, radar, icons, message line and bottom box out of the game's screen and places
  them round the full map. Popups are the boxes the game draws (hook at 1120:AD43:
  DS:SI = x, y, width/8, height/8), shown over the dimmed map; full
  screens (radar, council, disk, intro) are shown as they are. F9 shows the original screen.
- A left click on the map scrolls the game's view there and clicks the same spot (GameWindow.ClickInGame).
  Building: house icon, pick, square button, click the ground.
- The pointer: the game's two drawing loops (1120:FB09 and 0747) are skipped and its picture is the Windows
  cursor (GamePointer.cs).
- Effects: the water glint and the explosions taken from list 659B were removed (reported as moving disks).
- Test the real window from a script: ownpointer, uiopen, uiclick, uikey, uiwait, uishot.
- Icon: port\Utopia.ico, made from icon.png (sizes 16-256). Remake it if the picture changes.
- Music: PC music1-4 are the Amiga title and in-game 1-3 in the same numbering (checked by melody; same lengths,
  about 153, 511, 359, 430 s). Default: the picked tune repeats. F6 (SoundService.Sequence): when it ends,
  the next of Music 2, 3, 4 follows, played from the C# side's own copy at segment E000. Not remembered.
- Intro music is tune 4 (the owner identified it by ear), not the music1 the PC intro loads: SoundService
  swaps it for the first program only, GS and Amiga alike. The disk screen's Music 1-4 are unchanged.
- F5: reverb on the Amiga tunes (Sound/Reverb.cs, Freeverb arrangement; amounts at the top). Off at each start.
- The intro reads only the keyboard: while it runs (Dos.Next not yet empty) a click in the window is Space.
- Selected square: ds:2D94 row, 2D95 column from the view corner (FF none); the game flashes tile 58 there.
  The full map instead draws tile 58 on the cell under the pointer, steady: always solid;
  a building or tall scenery on that cell is drawn at 50% over it. Edge scrolling: GameWindow.ScrollAtEdges (6 pixels, 900 a second).
- Lamp and crystal glows are cut off by whatever stands nearer (MapRenderer depth, column + row).
- The landing pad (tiles 71-74) gets no glow.
- Above zoom 3.5 the map is smoothed with two ScaleFX passes (x9, 64-pixel squares), then shrunk to fit.
- The game starts every scenario with its view at (48,34); the full map centres on the colony when a different one appears.
- The date, money and quality readouts and the corner view are drawn without their grey backing (Ui/Hud.cs).
- The game's four scroll buttons (216,122 46x30) sit bottom right on the full map and scroll the full map itself.
- Number boxes (NumberEntry.cs): all go through 1120:6D78; buffer DS:00EE, length DS:FD70, money dword DS:1ED1.
  - and + buttons show beside the box while it waits (Ui/Stepper.cs). F4 is a money cheat (keeps 9,999,999).
- With a game window open every key goes to the game (digits used to be taken for unit groups).
- Screens with values to click (loops 1120:A818, B889, C0B7) have their click areas highlighted (NumberEntry.Clickable).
- The original screens are shown 320 x 200 with square pixels (16:10), not stretched to 4:3.
- Map word flags: 0x8000 ore, 0x0800 fuel, 0x0400 colony building. Deposits show within 5 cells of a building
  (1120:9607); radar cover is discs by tile (1120:980E). Map/Survey.cs; buttons ORE, FUEL, RANGE bottom left.
- Amiga tune reverb is on by default (F5).
- Flux pods are tiles 0-2; any other building needs one within the 24 x 24 cells round it (1120:1CE8).
  Map switches ORE, FL, RANGE, POWER sit under the icon panel, drawn from its art (Ui/SwitchPanel.cs).
- Zoom - and + step 25, 50, 100, 200, 300, 400% (100% = one window pixel per art pixel) under the map switches; the wheel now reaches 25% too.
- Power view: violet tint and edge, animated arcs between flux pods within range (Effects/PowerArcs.cs).
- Deposit markers: ore brown, fuel black.
- The game animates only the 8 x 8 cells it shows (1120:2EA5: pods words 1-3, two radar sets 6-9 and 10-13);
  GameMap.AnimateOutsideView keeps the rest in step. Never repaint by posting from OnPaint: it starves the timer.
- The game's main loop (and so its animation) runs about 17.5 times a second; the map redraws on each step
  (Machine.AnimationSteps). Sampling on a separate clock made buildings skip and flicker.
- F3: fast (the default in play: loop 30/s, buildings animate every other pass, 15/s) or original (15/s both, as
  the user remembers it). The loop waits for retrace, so in play the emulated screen is 60 Hz (intro 70) with
  processor x0.875 or x2 (Machine.OriginalSpeed, FastSpeed). Calendar and music follow the timer and do not change.
  Skipped animation passes: 1120:2ED2 jumps to 2EE4.
- Version 1.0. The build number (port/Utopia.csproj, BuildNumber) goes up with every change to the exe.
- A new building raises dust and smoke (MapEffects.Construction); the transporter is for units and teleports.
- Map clicks queue up (one is passed to the game at a time) and may slip 14 px before counting as a drag.

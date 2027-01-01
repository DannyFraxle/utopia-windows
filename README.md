# Utopia on Windows

Utopia: The Creation of a Nation (Gremlin, DOS) playing on Windows 11, with a full-window map,
ScaleFX smoothing, zoom, box-select unit control, lighting effects, and the Amiga version's sound
and music or General MIDI.

**No game files are included.** You need your own copies:

- `pc dos/`: the DOS version.
- `amiga whdload/`: the Amiga disk images (`Disk.1`), for Amiga sound. `--sound gs` plays without them.

## Build and run

Needs the .NET 9 SDK.

    dotnet run -c Release --project port

## State

Parts of the original program are being replaced by C# one at a time; the rest runs on a built-in
8086 core. `NOTES.md` records what is done and how it works.

ScaleFX is by Sp00kyFox, under the MIT licence (see `port/Scaling/ScaleFx.cs`).

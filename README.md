# TrackpadEdge

A small Windows tray app: slide a finger left/right along the edge of your touchpad.

- **Bottom edge** = volume
- **Top edge** = brightness (laptop screen only)
- **Double tap / click the bottom-right corner** = next track
- **Double tap / click the bottom-left corner** = previous track
- **Rest a finger in the top-right corner for 1 second** = play / pause

Touches that start right after a keypress are ignored, to avoid palm triggers while typing.

Tray icon menu: Enabled, Swap edges, Start with Windows (on by default), Quit.

Requires Windows 11 and a precision touchpad.

## Build / run
No SDK needed; uses the C# compiler built into Windows. Quit the app before rebuilding.

    powershell -ExecutionPolicy Bypass -File build.ps1
    .\TrackpadEdge.exe            # normal
    .\TrackpadEdge.exe --debug    # writes debug.log (touch positions, pad detection)

## Tuning (top of `EdgeApp` in TrackpadEdge.cs)
- `EdgeFraction` - edge zone size (default 3% of pad height)
- `ReleaseFraction` - a slide stops if the finger strays this far from its edge (default 8%)
- `TypingGuardMs` - how long touches are ignored after a keypress (default 500)
- `Gain` - swipe sensitivity (default 1.4 = ~70% of pad width for 0-100%)

## License
[MIT](LICENSE)

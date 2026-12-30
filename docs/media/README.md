# App screenshots

The [project overview](../../README.md) pairs a Linux host capture of the webOS app with a Windows test render of Dragon Connect. The TV example is from December 12, 2026 and the Windows panel is from December 15, 2026. These examples use isolated data. For the physical LG trial, see the [direct receiver record](../dragon-test-candidate.md#evidence-since-the-initial-preflight).

| Image | What it shows |
| --- | --- |
| [Connection](native-connection.png) | The Dragon bridge preset selected with dry run on. The desktop address is empty and the daemon is stopped. |
| [Input](native-input.png) | Protocol dimensions, Meta settings and cursor nudge. Plaintext approval is off. |
| [Handoff](native-handoff.png) | The initial local corner reference. Saving it leaves the desktop layout alone. |
| [Diagnostics](native-diagnostics.png) | Host renderer and permission status before running a probe. |
| [Dragon Connect](dragon-connect.png) | The real Windows flyout drawn offscreen with simulated 48 kHz playback at 40%, laptop entry paused and TV entry allowed. |

## Reproduce the TV panels

The 0.4.1 Linux Release build rendered the four 1920 × 1080 PNGs through SDL2, GLES2 and Mesa llvmpipe under Xvfb. Each PNG has a matching JSON report. We used the installed Arial Narrow font for Connection to fit the full profile name and the host default for the other panels. No fonts are distributed.

After a [host build](../../native/docs/BUILD.md), point `build` at the directory with the executables and `font` at an installed narrow TrueType font. From the repository root, run this in Bash with Xvfb and xauth available.

```bash
(
  set -eu
  build="$PWD/native/build/desktop"
  font="/absolute/path/to/installed/narrow.ttf"
  out="$PWD/.ai/evidence"
  mkdir -p "$out"
  out=$(mktemp -d "$out/screens.XXXXXXXX")
  runtime=$(mktemp -d)
  "$build/synergy-daemon" --runtime-dir "$runtime" &
  pid=$!
  trap 'kill "$pid" 2>/dev/null || true; wait "$pid" || true' EXIT
  export LIBGL_ALWAYS_SOFTWARE=1 SDL_VIDEODRIVER=x11
  capture() {
    name=$1
    shift
    xvfb-run -a -s '-screen 0 1920x1080x24' "$build/synergy-tv" \
      --runtime-dir "$runtime" --width 1920 --height 1080 --frames 35 \
      --screenshot "$out/native-$name.png" --report "$out/native-$name.json" "$@"
  }
  echo '[{"frame":12,"type":"click","x":950,"y":600}]' > "$out/profile.json"
  capture connection --view link --font "$font" --qa-events "$out/profile.json"
  for panel in input handoff diagnostics; do capture "$panel" --view "$panel"; done
  echo "$out"
)
```

The synthetic click selects the packaged profile. It never saves, connects or starts real input.

## Reproduce the Windows flyout

Run the [Windows checks](../../desktop/dragon-tray/README.md#build-and-verify) with an output PNG path. The WinForms fixture draws the flyout and its child controls with sample states and a generic laptop label. It uses a private test channel without real playback or pairing. Theme and display scaling can affect the result. The example uses the dark theme at 376 × 563 pixels.

The SVG badges are static labels. The TV verification badge refers to acceptance of the packaged candidate.

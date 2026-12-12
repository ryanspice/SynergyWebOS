# Dragon Controls for Windows

Listen to an LG TV through your PC and choose where your pointer can leave the desktop. Click the two-screen icon in the Windows notification area to open the panel.

<table>
  <tr>
    <td width="42%" align="center"><a href="../../docs/media/dragon-controls.png"><img src="../../docs/media/dragon-controls.png" width="376" alt="Dragon Controls with TV audio at 40 percent, laptop entry paused and LG C3 entry allowed"></a></td>
    <td valign="top">
      <p><strong>LG TV audio</strong> · Start or stop playback on the Windows default output. Drag the slider to change the PC listening level.</p>
      <p><strong>Pointer crossings</strong> · Leave the TV available while you pause entry to the laptop. Each switch affects only the mapped exits to that destination.</p>
      <p><strong>Lock to this PC</strong> · Temporarily block all mapped exits. Audio keeps playing.</p>
      <p><strong>Volume mixer</strong> and <strong>Open Dragon</strong> take you to the corresponding Windows audio and Dragon controls.</p>
    </td>
  </tr>
</table>

*The [Windows test render](../../docs/media/README.md) uses sample routes, a generic laptop label and simulated playback.*

## How it connects

Dragon Controls is a separate .NET 8 app. It reads the primary PC’s existing Dragon layout and applies local pointer guards. Pair devices and arrange screens in Dragon. The [TV input receiver](../../native/dragon-peer/README.md) works independently of the tray, as does the [compatibility bridge](../input-bridge/README.md).

**Before the first launch**, [build the app](#build-and-verify) and [configure the local paths](#local-configuration). Playback requires an existing trusted SSH connection and a supported LG playback mixer. The app never enrolls a device or approves a certificate.

## Run

Start `DragonControls.exe` to place the two-screen icon in the notification area. A second launch shows the existing panel. Left-click toggles the panel, Escape dismisses it and right-click opens the menu. The app creates its window once and reads status locally. It has no startup entry.

* `--show` opens the panel.
* `--start-audio --show` starts one receiver if absent, then opens the panel.
* `--stop-audio` requests only audio shutdown.
* `--listen --volume 40` is the session-local receiver entry point. The default level is 40 percent. The tray can exit without interrupting audio. One tray process and one receiver process are normal.

Audio uses the existing, separately verified SSH operator setup and a fixed playback mixer on the tested LG, followed by shared-mode Windows WASAPI. The receiver only reads the named LGSIC playback mixer. It has no microphone fallback, audio archive or inbound listener. Keep this local development utility on the owner's PC. A managed product needs a supported TV-side audio source and a least-privileged enrollment and transport design. No audio passes through Dragon.

## Pointer controls

A route switch allows or blocks physical pointer entry at the named destination's mapped boundaries on the PC. Lock to this PC blocks all mapped exit segments. Neither function locks Windows, removes a pairing, suspends clipboard sharing, cancels a remote session, intercepts hotkeys, or substitutes for independent Stop. The optional Windows mouse filter is installed only while a block is active. It checks move coordinates, ignores injected events and stores no pointer history. Exiting the companion releases the guard. All crossing choices start clean on launch.

Availability follows the specified primary's generated link table. A route is not proof that a device is online. Reverse links, unlisted destinations and known legacy aliases do not activate native device rows. Keep the legacy list accurate. The guard reads one selected profile, so after a profile switch, verify its configured path and restart the companion. Edge filtering assumes a rectangular Windows desktop. Custom portals, overlaps, nonrectangular desktops and alternate input paths require independent verification.

## Build and verify

Use an x64 Windows .NET 8 or later SDK with matching .NET 8 Desktop runtime. From the repository root run the following in PowerShell.

```powershell
dotnet build desktop/dragon-tray/DragonTray.csproj -c Release --artifacts-path .ai/evidence/dragon-controls/build --output .ai/outbox/dragon-controls
dotnet build desktop/dragon-tray/checks/Checks.csproj -c Release --artifacts-path .ai/evidence/dragon-controls/test
& .ai/evidence/dragon-controls/test/bin/Checks/release/Checks.exe .ai/evidence/dragon-controls/panel.png
```

The checks use synthetic profiles, a private test channel and an offscreen render. Live endpoint testing remains separate. Build outputs require NAudio.Wasapi and NAudio.Core 2.3.0. Keep the two DLLs and .NET runtime files beside the executable.

## Local configuration

A local `settings.json` beside the executable specifies `TvAddress` (verified IPv4), `IdentityPath` and `HostKeysPath` (absolute paths to existing operator-managed files), `AudioChannel` (a unique local IPC name), `Profile` (absolute path to the active generated synergy-server.conf), and the arrays `BookNames`, `TvNames`, `LegacyNames`. Never place credential material in this file. Never commit the machine's settings or use a legacy alias as proof of membership. This code does not enroll, prompt for credentials or change a host key. Stop and check the target again if its identity changes.

# Dragon Controls for Windows

This independent .NET 8 Windows companion provides a taskbar flyout for TV audio and local pointer crossings. It does not modify the vendor binaries, sign in, pair computers, approve certificates, join a Dragon profile, replace the webOS client or enable compatibility mode.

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

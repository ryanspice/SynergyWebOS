# Dragon Connect for Windows

Listen to an LG TV through your PC and choose where your pointer can leave the desktop. Click the two-screen icon in the Windows notification area to open the panel.

<table>
  <tr>
    <td width="42%" align="center"><a href="../../docs/media/dragon-connect.png"><img src="../../docs/media/dragon-connect.png" width="376" alt="Dragon Connect with TV audio at 40 percent, laptop entry paused and LG C3 entry allowed"></a></td>
    <td valign="top">
      <p><strong>LG TV audio</strong> · Start or stop playback on the Windows default output. Drag the slider to change the PC listening level.</p>
      <p><strong>Pointer crossings</strong> · Leave the TV available while you pause entry to the laptop. Each switch affects only the mapped exits to that destination.</p>
      <p><strong>Lock to this PC</strong> · Temporarily block all mapped exits. Audio keeps playing.</p>
      <p><strong>Reconnect audio</strong> refreshes the TV session. <strong>Volume mixer</strong> opens the Windows mixer.</p>
    </td>
  </tr>
</table>

*The [Windows test render](../../docs/media/README.md) uses sample routes, a generic laptop label and simulated playback.*

## Daily use

Open Dragon Connect from Start, the desktop or the two-screen notification icon. The right-click menu provides audio, pointer lock and **Allow all crossings** without opening a separate window. **Advanced → Synergy pairing and layout** opens vendor setup for enrollment and screen arrangement. Input sharing, updates and pairing remain with the installed backend. Dragon Connect never starts the vendor GUI automatically.

Pointer rows show the mapped edge and range. Left and right edges run from top to bottom. Top and bottom run from left to right. A top edge of 0–2% is the leftmost two percent. The tray reads the configured layout every three seconds and recognizes versioned Dragon Core installation directories without hard-coding a version. Check the selected profile after a vendor update that changes its location.

## Connection health

The header reports the Windows Dragon Core process and whether a TCP connection from the configured TV is established on the default bridge port (24802). Custom ports and direct Dragon sessions are outside that indicator. A socket does not confirm remote input acceptance. Pointer controls continue to follow the selected layout, even when a device misses a network check.

While TV audio is active, the tray checks the configured TV and its local IPv4 gateway approximately once a second in the background. The last 40 TV checks stay in memory. Taller bars mean slower responses. A full warning bar indicates a missed reply. An unanswered ping can also mean the device filters ICMP. No probe changes routes, starts a service or interrupts a working stream. Switching off audio stops active probes. Reading local TCP state continues.

- **Watching video** uses the default 160 ms starting queue. Keep Listening mode off for the shortest delay.
- **Listening mode** trades video synchronization for continuity during longer interruptions. The switch starts with four seconds of queued playback and adapts up to six seconds after long gaps, so expect a short pause. Audio stays stereo at 48 kHz. The slider adjusts already buffered audio immediately. The mode survives a reconnect. The tray remembers the last confirmed volume and mode under %LOCALAPPDATA%/Dragon Connect/playback.json. On a first start it uses 40 percent and video timing. Playback starts only on request.
- **Reconnect TV audio** in the right-click menu replaces just the receiver’s audio connection and keeps its level and mode. It can also skip the current network retry delay. Use the audio switch to retry an offline setup failure.
- **Connected · TV is quiet** means packets are arriving without a recent signal above the receiver threshold. This can happen with paused or silent content. The queue depth, gap count and reconnect counter cover the current receiver session.

## How it connects

Dragon Connect is a separate .NET 8 app. It reads the primary PC’s existing Dragon layout and applies local pointer guards. Pair devices and arrange screens in Dragon. The [TV input receiver](../../native/dragon-peer/README.md) works independently of the tray, as does the [compatibility bridge](../input-bridge/README.md).

**Before the first launch**, [build the app](#build-and-verify) and [configure the local paths](#local-configuration). Playback requires an existing trusted SSH connection and a supported LG playback mixer. The app never enrolls a device or approves a certificate.

## Run

Start `DragonConnect.exe` to place the two-screen icon in the notification area. A second launch shows the existing panel. Left-click toggles the panel, Escape dismisses it and right-click opens the menu. The app creates its window once and reads status locally. For a quiet sign-in, point one user Startup shortcut at DragonConnect.exe with --background. Use --show for Start and desktop shortcuts. The app does not register shortcuts itself. Existing Dragon Controls audio sessions use the same IPC channel and can keep playing while the new tray takes over. Run only one tray at a time.

* `--show` opens the panel.
* `--start-audio --show` starts one receiver with the saved preferences if absent, then opens the panel.
* `--stop-audio` requests only audio shutdown.
* `--listen --volume 40` is the session-local receiver entry point. The direct command defaults to 40 percent. Add `--reserve` to start in Listening mode. The tray can exit without interrupting audio. One tray process and one receiver process are normal.

Audio requests lossless SSH compression to reduce traffic on compressible sources. Savings vary with the signal. It uses the existing, separately verified SSH operator setup and a fixed playback mixer on the tested LG, followed by shared-mode Windows WASAPI. The receiver only reads the named LGSIC playback mixer. It has no microphone fallback, audio archive or inbound listener. Keep this local development utility on the owner's PC. A managed product needs a supported TV-side audio source and a least-privileged enrollment and transport design. No audio passes through Dragon.

## When playback breaks up

Leave **LG TV audio** on during a short outage. **Reconnecting to TV** means the receiver is restoring the audio connection. **Restoring output** means it is reopening the Windows speaker while it continues reading from the TV. Either way the switch still stops playback and the slider keeps your chosen level. Neither action restarts Synergy, changes a pairing or adjusts the TV or system volume.

The receiver waits up to eight seconds for the next complete audio block before reconnecting. This grace period does not add playback latency. A gap longer than the available reserve can still be audible. The receiver retries recognizable temporary network errors. After successful playback it also allows four recovery retries if a new connection explicitly reports a busy mixer or a remote close before delivering audio. The delay between attempts grows from one to sixteen seconds. If the TV is sending silent samples the connection stays open. If the first packet never arrives and SSH reports a trust, login or unknown setup failure, the switch shows **TV unavailable · retry**. Verify the address, existing trust and mixer before retrying. The app never accepts a new host key. On LG systems with Python 3 the capture command watches only its own recorder. It ends that child if the mixer reports XRUN under the same owner and the child remains blocked on its output pipe for eight seconds. Without Python it runs the original direct recorder.

The receiver keeps 48 kHz stereo. Video mode starts at 160 ms and can raise its target to 480 ms after late arrivals. The queue has another 160 ms of headroom. Sustained clock differences or late bursts can adjust playback speed by up to 0.42 percent to bring the queue back toward its normal range. On overflow it blends into newer samples. On an empty queue it fades down, waits for enough audio and fades back up. Listening mode starts at four seconds with one second of extra queue space above its current target. After a minute without a larger gap, the target can fall 40 ms every ten seconds toward the chosen minimum. The receiver reports both actual depth and target in local status. A long outage or a closed connection can still be audible. These queue sizes exclude TV capture, network and Windows output latency.

The local status map separates packet blocks, render callbacks, buffer depth, empty-queue events (`underruns`), missing frames filled with silence (`starved_frames`), discarded frames (`trim_frames`), timing adjustments (`corrected_frames`), output recovery attempts and audio reconnects. Counters cover the current receiver process. A render callback alone cannot establish audible sound.

## Pointer controls

A route switch allows or blocks physical pointer entry at the named destination's mapped boundaries on the PC. Lock to this PC blocks all mapped exit segments. Scroll Lock on this PC does the same for as long as it is on, and never stops a pointer that is already on another device from coming back. Neither function locks Windows, removes a pairing, suspends clipboard sharing, cancels a remote session, intercepts hotkeys, or substitutes for independent Stop. The optional Windows mouse filter is installed only while a block is active. It checks move coordinates, ignores injected events and stores no pointer history. Exiting the companion releases the guard. All crossing choices start clean on launch.

Availability follows the specified primary's generated link table. A route is not proof that a device is online. Reverse links, unlisted destinations and known legacy aliases do not activate native device rows. Keep the legacy list accurate. The guard reads one selected profile, so after a profile switch, verify its configured path and restart the companion. Edge filtering assumes a rectangular Windows desktop. Custom portals, overlaps, nonrectangular desktops and alternate input paths require independent verification.

## Build and verify

Use an x64 Windows .NET 8 or later SDK with matching .NET 8 Desktop runtime. From the repository root run the following in PowerShell.

```powershell
dotnet build desktop/dragon-tray/DragonTray.csproj -c Release --artifacts-path .ai/evidence/dragon-controls/build --output .ai/outbox/dragon-controls
dotnet build desktop/dragon-tray/checks/Checks.csproj -c Release --artifacts-path .ai/evidence/dragon-controls/test
& .ai/evidence/dragon-controls/test/bin/Checks/release/Checks.exe .ai/evidence/dragon-controls/panel.png
```

The checks use synthetic profiles, a private test channel, simulated outages and an offscreen render with network probes disabled. Live endpoint testing remains separate. Build outputs require NAudio.Wasapi and NAudio.Core 2.3.0. Keep the two DLLs and .NET runtime files beside the executable.

## Local configuration

A local `settings.json` beside the executable specifies `TvAddress` (verified IPv4), `IdentityPath` and `HostKeysPath` (absolute paths to existing operator-managed files), `AudioChannel` (a unique local IPC name), `Profile` (absolute path to the active generated synergy-server.conf), and the arrays `BookNames`, `TvNames`, `LegacyNames`. For the compatibility bridge, an optional bridge-screen.txt beside the executable names one exact TV screen in the selected layout. It enables the local TV guard for those exits only. It never overrides legacy or Book classifications, establishes identity or creates a direct Dragon enrollment. Never place credential material in these files. Never commit the machine's settings or use a legacy alias as proof of membership. This code does not enroll, prompt for credentials or change a host key. Stop and check the target again if its identity changes.

### Network status

Right-click Dragon Connect and choose **Network status…** to inspect Windows link rates, the route to the TV, gateway and TV replies and the TV input bridge. Link rate is the negotiated speed, not measured throughput. A previously established bridge shows restoring for five seconds after the first missing sample. The receiver permits up to four extra early EOF retries within 45 seconds of a Windows address change after successful playback. Key and login failures stop automatic recovery.

Optional Book monitoring uses a local book-monitor.json next to the executable with string fields Alias (existing OpenSSH host alias) and TrustedAddress (original IPv4 known_hosts entry). It requires preconfigured batch authentication. The panel queries adapter state and the established desktop input socket on port 24800 when opened, on refresh and every 30 seconds while visible. Private IPv4 answers for Alias.local may provide alternate routes, always checked against the original host key. Unavailable management does not imply input disconnected. Windows controls adapter preference and Wi-Fi joining. Dragon Connect never stores wireless credentials or changes routes.

## Controllers

Right-click the tray icon and choose **Controllers…** to set, for each of the four
Windows controller slots, whether it is sent to the TV and how much stick drift to
ignore. **Fix drift** measures the resting sticks and fills in the dead zones. The
input bridge picks up changes within half a second while the TV has focus.

Settings belong to the Windows slot, not to a particular pad. They change only what
the TV receives: PC games still see the pad. Pads paired directly to the TV are
covered by `native/pad-fix`. This feature is a draft: it has passed synthetic
checks only and still needs a trial with a real controller.

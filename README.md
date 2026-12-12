# SynergyWebOS

![Candidate version 0.4.1](docs/media/badges/version.svg)
![C++20](docs/media/badges/cpp.svg)
![SDL2 and GLES2](docs/media/badges/runtime.svg)
[![MIT license](docs/media/badges/license.svg)](LICENSE)
[![Host verified, candidate TV acceptance pending](docs/media/badges/verification.svg)](native/docs/VERIFICATION.md)

**Use your computer’s keyboard and mouse on a rooted LG webOS TV.**
Move the pointer across a screen edge to enter the TV, then cross back to the computer. A native C++ app manages the connection. A separate daemon delivers input through Linux uinput.

**Direct Dragon input is experimental.** On an LG C3, the standalone development receiver joined a Dragon 4.1.0 profile and the tester confirmed pointer entry and return through two small corner zones. The receiver is separate from the 0.4.1 app package. The packaged candidate still needs an attended hardware test. This independent project has no affiliation with Synergy.

![SynergyWebOS connection settings on a Linux host](docs/media/native-connection.png)

*The Linux host rendered this screen with SDL2 and GLES2 before the 0.4.1 input changes. See the [TV test record](native/docs/TV-EXECUTION.md) for hardware evidence.*

## Choose a connection

| Goal | Component | What works today |
| --- | --- | --- |
| Join Dragon directly from a development TV | [Go peer and C++ input receiver](native/dragon-peer/README.md) | Attended enrollment, authenticated reconnect and visible pointer movement were tested on one TV. Typing and long-running operation remain open. This path requires no PC bridge. |
| Use the packaged app's Dragon compatibility profile | [PC input bridge](desktop/input-bridge/README.md) | This profile requires a paired bridge. Mutual TLS protects the TV-to-bridge connection. The server still needs the classic input path. |
| Use a classic Synergy server | [Native TV app](native/README.md) | Direct classic input requires explicit consent to plaintext on a trusted private network. |
| Control crossings and listen to the TV on Windows | [Dragon Controls](desktop/dragon-tray/README.md) | An optional .NET tray utility controls local pointer boundaries and separate audio playback on the tested setup. It cannot pause a remote peer or stream audio through Dragon. |

The [test record](docs/dragon-test-candidate.md#evidence-since-the-initial-preflight) separates the December 8 bridge trial from the December 12 direct receiver trial. Each used a different input path. A successful desktop Pause/Resume does not establish that the TV can independently release held input.

## Before using a TV

- **Plan recovery first.** Keep the remote control and an independent way to stop the daemon. Closing the app leaves the daemon running. Save both the accepted app and its matching private runtime before replacing either.
- **Separate installation from input access.** The IPK provides the app. A maintainer must separately provision the private runtime and uinput access on a compatible rooted TV. Review [permissions and pairing](native/docs/SECURITY.md) and the [release checklist](docs/native-release.md). Keep listeners off the public Internet.
- **Check the feature you need.** The [input guide](native/docs/INPUT-0.4.1.md) covers media keys, extra mouse buttons and up to four focus-gated XInput controllers over the bridge. The PC may still receive controller input. Physical controller and media behavior awaits verification. Clipboard sync, file transfer, raw HID forwarding and rumble return are unavailable.

## Build and test on a host

Start with a Linux host or WSL. Install a C++20 compiler, CMake, Ninja, Python 3, OpenSSL 3 and its CLI, plus development packages for SDL2, GLES2, FreeType, json-c, PNG and OpenSSL. Use Xvfb and xauth for headless UI tests. The optional LS2 fixtures also require GLib development headers, pkg-config and the pinned headers in the [build guide](native/docs/BUILD.md).

From the repository root on Windows, select a WSL distribution with those dependencies.

```powershell
pwsh ./native/scripts/Build-Desktop.ps1 -Distribution YOUR_BUILD_DISTRO
```

For Linux commands, sanitizers and ARM32 packaging, follow the [native build guide](native/docs/BUILD.md). Run the stage audit before packaging. A host build needs no access to a live TV. The retained [0.3.4 web app](app/README.md) has a separate migration build.

## Verify a change

Run the repository checks in PowerShell 7. Include new source files during review.

```powershell
pwsh ./scripts/check-repo-guards.ps1 -IncludeUntracked
pwsh ./scripts/check-docs-links.ps1 -IncludeUntracked
```

Follow [Testing](TESTING.md) for component checks. For a live candidate, record the app, private runtime and PC versions, verify input in both directions, and test independent Stop with a disposable field. Keep visible results separate from connection logs. Read the [Dragon test plan](docs/dragon-test-candidate.md) for the exact sequence.

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md) · [Release notes](docs/release-notes-0.4.1.md) · [MIT license](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

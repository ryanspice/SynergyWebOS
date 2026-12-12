# SynergyWebOS for LG TVs

Use a PC keyboard and mouse in webOS apps. The native 0.4.1 candidate gives you four panels for setting up input and checking what the TV receives.

![Connection screen with dry run on and the Dragon bridge profile selected](../docs/media/native-connection.png)

**Connection** · Choose the desktop profile and enter the address and TV screen name. Keep **Dry run** on while checking the event counter. **Close UI** leaves the daemon running. Use **Stop / release input** to request a stop, then verify that held keys and buttons actually release.

| Input | Handoff |
| --- | --- |
| [![Input panel with protocol dimensions, Meta behavior and cursor nudge](../docs/media/native-input.png)](../docs/media/native-input.png) | [![Handoff panel with a corner and delay saved as local reference values](../docs/media/native-handoff.png)](../docs/media/native-handoff.png) |
| Set the coordinate space, Meta hold time and optional cursor nudge. | Keep a local reminder of your preferred corner and delay. Configure the real crossing in the desktop server. |

<details>
<summary><strong>Diagnostics</strong> · Inspect permissions, daemon messages and the renderer</summary>

![Diagnostics showing the read-only probe and host renderer](../docs/media/native-diagnostics.png)

The read-only probe helps distinguish a running UI from a daemon that can deliver input. The host example has no TV input privileges.

</details>

*All four [0.4.1 screenshots](../docs/media/README.md) came from an isolated Linux dry run. See the [TV record](docs/TV-EXECUTION.md) and [direct Dragon trial](../docs/dragon-test-candidate.md#evidence-since-the-initial-preflight) for hardware results.*

## Choose the input path

- **Packaged app** · The Dragon preset uses the [desktop input bridge](../desktop/input-bridge/README.md). The IPK includes the UI, while real input needs a separately provisioned daemon and [LS2 helper](ls2/README.md) on a compatible rooted TV.
- **Direct Dragon** · The [experimental peer and receiver](dragon-peer/README.md) join a profile without a bridge. They run separately from this app. The LG C3 trial confirmed pointer entry and return. TV typing and independent Stop still need testing.
- **Windows controls** · The [optional tray app](../desktop/dragon-tray/README.md) manages local crossings and separate TV playback. You can use the TV input path without the tray.

[Build for Linux or ARM32](docs/BUILD.md) · [Input guide](docs/INPUT-0.4.1.md) · [Security](docs/SECURITY.md) · [Verification](docs/VERIFICATION.md) · [Project overview](../README.md)

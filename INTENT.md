# Project intent

SynergyWebOS lets a desktop keyboard and mouse control a rooted LG webOS TV.
The native C++20 UI uses SDL2, GLES2 and FreeType. A separate daemon drives
Linux input devices and can keep running when the UI closes. The UI has no
browser, Python or Node runtime requirement.

## Current boundaries

- The classic client handles absolute pointer movement, buttons, typing, wheels and bounded Home and Alt+Tab shortcuts. Handoff values are local references. The TV does not edit the desktop layout.
- The optional [input bridge](desktop/input-bridge/README.md) adds authenticated transport and focus-gated XInput state. The Dragon product profile still uses the bridge. Its encrypted compatibility route is distinct from peer enrollment.
- [Windows controls](desktop/dragon-tray/README.md) manage local edge crossings and an independent audio receiver. Blocking pointer entry leaves the peer enrolled. It does not revoke access or release a held key.
- A first-class Dragon TV secondary is the goal. [The development receiver](native/dragon-peer/README.md) has demonstrated attended enrollment, authenticated reconnect and physical pointer crossing. Before shipping it, verify text input, independent Stop with held keys, reconnection across sleep and full recovery on the target. Do not silently fall back to a legacy connection.
- Preserve [0.3.4](app/README.md) for migration. Retain the dated 0.4.0 pointer result separately from later candidates.

## Limits

A TV app install grants no root access. Keep the privileged runtime and narrowly authorized helper separate. No dock, generic launcher, controller suppression, universal HID forwarding, system clipboard, file transfer or automatic settings migration is claimed. Do not distribute vendor binaries, recovered code, private credentials or installation material. See [security](SECURITY.md) and [release requirements](docs/native-release.md).

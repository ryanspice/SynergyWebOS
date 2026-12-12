# Third-party notices

This is an independent implementation used with the products below, not a
redistribution of proprietary Synergy/LG components. Distinguish tracked source
from binary distributions and protected local research; ignored research is not
part of a publishable source/package inventory.

## Synergy (Symless Ltd.)

- The TV app talks to a Synergy 3 server/core running on the PC.
- The Synergy 3 application, core binaries, Electron bundle (`app.asar`),
  license/activation data and config/database are **not** part of this project
  and **must not** be committed, packaged or redistributed.
- "Synergy" is a trademark of Symless Ltd. This is an independent, unofficial
  project, not affiliated with or endorsed by Symless Ltd. Get your own
  Synergy license from <https://symless.com/synergy>.
- Direct classic input is unencrypted; the optional project companion adds its
  own mutually authenticated TV-to-companion transport, not proprietary Synergy
  TLS negotiation. Check the
  applicable Symless EULA (<https://symless.com/synergy/legal/eula>) for your
  own use.

## LG webOS / webOS OSE tooling

- `@webos-tools/cli` (Apache-2.0) is used as a development tool. It is not
  vendored. Its dependency tree carries their own licenses. See
  <https://github.com/webos-tools/cli>.
- The Homebrew Channel for webOS (webOS Homebrew Project) is required on the TV
  to run root services. It is not bundled here.
- "LG" and "webOS" are trademarks of LG Electronics. This project is not
  affiliated with or endorsed by LG Electronics.

## Windows controls

The optional Windows tray uses [NAudio](https://github.com/naudio/NAudio)
for playback. NAudio.Wasapi and NAudio.Core 2.3.0 are MIT-licensed
(© Mark Heath 2026). Retain the upstream copyright and MIT license
when distributing these libraries. They are separate from the TV package.

## Runtime dependencies of the native app

The native 0.4.1 app is C++20. Build/runtime dependencies are not relicensed by
this project; their distribution inventory depends on the artifact:

- **SDL2** — zlib license (window, input and events).
- **FreeType** — FreeType Project License (FTL) / GPLv2 (text rendering).
- **json-c** — MIT license (configuration and IPC JSON).
- **libpng** — libpng License (icon/PNG loading).
- **zlib** — compression/runtime dependency; retain the supplied zlib notice
  when its binary is distributed.
- **OpenSSL 3** — authenticated bridge/companion build and platform dependency;
  retain the supplied OpenSSL notices with distributed binaries.
- The GLES2 renderer uses the TV's own driver.

The adapted Spice Home C++ foundation is MIT-licensed; its notice is retained in
`native/foundation/LICENSE` (installed as `FOUNDATION-LICENSE`). Provenance and
the original source hashes are recorded in `native/NOTICE.md`. No fonts or
third-party runtime libraries are bundled in this source handoff.

### Binary distribution boundary

- The dated 0.4.1 ARM app payload contains SDL2, json-c and zlib runtime files
  with their notices. It contains no fonts, pairing keys, OpenSSL runtime library
  or protected LS2 control helper. Platform/private runtime availability is a
  separate target gate; source presence does not prove dependency closure.
- The Windows input-companion bundle contains its executable, matching OpenSSL
  DLLs, the project MIT notice and OpenSSL notice. It contains no pairing material.
- The LS2 helper and private root runtime are separately provisioned; installing
  the app IPK does not automatically install/elevate them.

See [foundation provenance](native/NOTICE.md),
[native build guidance](native/docs/BUILD.md) and the
[companion distribution guide](desktop/input-bridge/README.md). Dated artifact
membership is not a complete licensing-compliance or current-source acceptance
claim; preserve the actual bundled notices and upstream terms.

The retained 0.3.4 web app (`app/`) ran in the TV's Chromium engine. It is
migration source, not the native runtime; any JavaScript library added to that
legacy package must be recorded here.

## Dev/build dependencies

Native build/test tools are documented in `native/docs/BUILD.md`; Python and
Node may be host audit/test tools, not TV runtime dependencies. Any introduced
web/tool dependency must be recorded in its owning manifest and notices.
`node_modules/` is never committed or treated as project source.

## Icons and fonts

Any bundled icon set or font is listed here with its source and license before
the first public release. Until then only self-authored or LG-provided system
icons may be used.

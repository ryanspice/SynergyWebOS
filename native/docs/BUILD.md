# Build, stage and validate

## Host builds

Use `scripts/Build-Desktop.ps1 -Distribution YOUR_BUILD_DISTRO` from
Windows/PowerShell; it invokes WSL CMake, Ninja and CTest. Select the distro
explicitly when your default does not have the build dependencies. Host builds
require OpenSSL 3 development headers/runtime and the `openssl` CLI in addition
to CMake, Ninja, Python, SDL2, GLES2, FreeType, json-c and PNG. Xvfb and xauth
provide headless UI checks. The wrapper creates short private POSIX test paths.
Equivalent Linux commands, run from `native/`:

```bash
fixture_root="$(mktemp -d /tmp/sy041.XXXXXX)"
trap 'rm -rf -- "$fixture_root"' EXIT
export SYNERGY_TEST_POSIX_ROOT="$fixture_root" TMPDIR="$fixture_root"
cmake -S . -B build/desktop -G Ninja -DCMAKE_BUILD_TYPE=Release -DSYNERGY_STRICT=ON
cmake --build build/desktop --parallel 4
ctest --test-dir build/desktop --output-on-failure
cmake -S . -B build/asan -G Ninja -DCMAKE_BUILD_TYPE=Debug -DSYNERGY_STRICT=ON -DSYNERGY_SANITIZE=ON -DSYNERGY_BUILD_UI=OFF
cmake --build build/asan --parallel 4
ASAN_OPTIONS=detect_leaks=1 ctest --test-dir build/asan --output-on-failure
```

The private fixture directory is temporary Linux filesystem scratch for Unix
sockets and 0600 pairing fixtures. Do not put it on a Windows/DrvFS mount or
retain generated pairing keys in source archives.

For the optional host-only LS2 lifecycle tests, install `pkg-config` and GLib
development headers. Populate an include directory with the five paths in
[`ls2-headers.sha256`](../tests/ls2-headers.sha256), from the official public
include trees for [LS2 `5bc38aa`](https://github.com/webosose/luna-service2/tree/5bc38aa348b35f5799f1bf9ed7c6cb513bc5f702/include/public)
and [libpbnjson `eb518b7`](https://github.com/webosose/libpbnjson/tree/eb518b7a0c4706c9191de069992ae49812fc4fbc/include/public).
Configure with `-DSYNERGY_ENABLE_LS2_TESTS=ON` and
`-DSYNERGY_LS2_TEST_INCLUDE_DIR=/absolute/path/to/headers`. CMake checks each
file against the manifest before compiling the transport and the fake runtime.
Run `ctest --test-dir <build> -R '^native-ls2-' --output-on-failure`. No Luna bus
is used; this option does not enable LS2 in the TV build or substitute for target
ABI checks.

Host fallback ABI declarations are retained from Spice Home for environments
with runtime libraries but no development headers. A target build rejects this
fallback. Prefer actual SDL/FreeType development headers on local desktops too.

For an explicit size-focused Release candidate, add
`-DSYNERGY_OPTIMIZE_SIZE=ON`. This enables `-Os`, function/data sections, link
garbage collection and Release interprocedural optimization after checking the
selected GNU/Clang toolchain supports it. It stays opt-in until target latency
and size are measured. Sanitizer builds reject this option. Keep the ordinary
Release build as the comparison; executable file bytes are not resident memory
or an IPK size. Preserve unstripped binaries/debug symbols for diagnosis and use
the selected SDK's strip tool on packaging copies before the stage audit.

For rendered UI checks (Xvfb is optional under working WSLg):

```bash
LIBGL_ALWAYS_SOFTWARE=1 MESA_GLES_VERSION_OVERRIDE=2.0 \
  xvfb-run -a -s '-screen 0 3840x2160x24' \
  python3 tests/native_qa.py --binary build/desktop/synergy-tv --out build/native-qa
```

No font files are distributed. Set `--font` to an installed readable font only
when automatic discovery does not match the target's fonts.

Host UI builds with testing enabled now include `synergy-ui-tests` and the
`native-ui-regressions` CTest entry. It exercises the actual Deck/worker with a
synthetic Unix broker and instruments real GLES texture uploads. The Python
wrapper uses Xvfb when installed (otherwise the existing display) and honors
`TMPDIR` for its disposable fixtures. It requires an installed font; none is
bundled, and this test is not installed into the TV stage.

For the Windows drvfs checkout, the fix-pass runner lives at
`.ai/evidence/fix-audit-1111/run-checks.py` in the repository root. Its `release`
and `asan` modes preserve test-source copies with only fixture paths relocated:
drvfs cannot supply private POSIX modes or Unix sockets. Retained outputs stay in
project-local `.ai/`; temporary synthetic `/run/synergy-fix-1111-*` fixtures are
removed and recorded in storage receipts. No product permission checks are relaxed.

## Real ARM32 target

The procedure below preserves the original 0.4.0 authoring/first-TV sequence.
Statements such as "no target build ran here" refer to that original run, not
the current repository. For the built 0.4.1 candidate, exact artifact and remaining
pairing/runtime/physical gates, read [INPUT-0.4.1](INPUT-0.4.1.md),
[dated TV execution](TV-EXECUTION.md) and
[current native release/rollback guidance](../../docs/native-release.md).
The current build also requires matching target OpenSSL 3 inputs; locate them
in the verified SDK/platform rather than mixing host libraries or guessing paths.

The reviewed SkiFree 1.0.0 build brief used SDL-webOS 2.32.10 and libpng 1.6.43,
with a verified ARM webOS SDK. This application additionally uses the homescreen's
FreeType and json-c path. Their headers/libraries must be for that SAME target.
This is a reference to the recovered build, not a claim those are the currently
installed versions in the user's workspace.

Within the already configured SDK environment, supply the real CMake toolchain:

```bash
export SYNERGY_WEBOS_TOOLCHAIN=/actual/verified/toolchainfile.cmake
export SYNERGY_WEBOS_BUILD_DIR="$PWD/.ai/evidence/native-arm/build"
export SYNERGY_WEBOS_STAGE_DIR="$PWD/.ai/evidence/native-arm/stage"
bash scripts/build-webos.sh \
  -DSDL2_INCLUDE_DIR=/actual/target/include/SDL2 \
  -DFREETYPE_INCLUDE_DIR=/actual/target/include/freetype2 \
  -DJSONC_INCLUDE_DIR=/actual/target/include \
  -DJSONC_LIBRARY=/actual/target/lib/libjson-c.so
```

The paths above are placeholders, not invented local installations. The native
source uses json-c's strict UTF-8 parser and parse-end API; the target's headers
and runtime must both provide these. Do not override compiler/sysroot checks or
mix host libraries into the target link. Build and stage paths must be fresh.

For a TV build with LS2 control, set `SYNERGY_ENABLE_LS2=ON`. Point
`SYNERGY_LS2_INCLUDE_DIR` at the public include root containing `luna-service2/`;
use the target SDK's GLib and glibconfig directories for `SYNERGY_GLIB_INCLUDE_DIR`
and `SYNERGY_GLIB_CONFIG_INCLUDE_DIR`. On the verified Starfish SDK, the matching
`pbnjson/c/` headers are already in the compiler sysroot. Do not put the complete
**host test** header cache ahead of them: even byte-identical copies are then
treated as project headers by Clang. Verify the five [header checksums](../tests/ls2-headers.sha256)
at their resolved paths and inspect the compiler dependencies of both the TV
transport and separate helper. No warning override or declaration shim is needed.

The script records ELF dependencies and symbol versions for all three binaries.
Review them against the exact SDK sysroot and TV. Stage only needed compatible
runtime libraries under `stage/lib/`, with regular dereferenced files, retaining
upstream notices. Do not bundle libc, the loader, GPU/Wayland libraries or fonts.
The supplied source archive contains no target libraries.

```bash
python3 scripts/audit-stage.py "$SYNERGY_WEBOS_STAGE_DIR"
ares-package "$SYNERGY_WEBOS_STAGE_DIR" -o /fresh/owner-reviewed/output
```

The stage auditor gates identity, files, ARM32 ELF and checksums. It records
needed libraries/symbol versions; it does NOT prove their resolution on a TV.
Audit the resulting IPK's contents and executable modes against that stage
before installation. No IPK is supplied because no target build ran here.

## Explicit TV acceptance sequence

This is the original first-session procedure. New 0.4.1 work must use the current
input/release gates above and preserve the accepted 0.4.0 app **and private runtime**
for rollback. It does not authorize a new install, provisioning or live change.

1. Keep the known-working 0.3.4 package/configuration available. Disable its boot
   hook and stop its client deliberately. Do not run two input daemons.
2. Install the independently audited native candidate. Launch through the TV's
   application manager, not a plain SSH process substituted for the real jail.
3. Check the actual app UID in its log/Diagnostics; verify SDL/GLES rendering,
   installed font selection, pointer scaling, D-pad, OK and Back.
4. From an existing owner-authorized root shell, inspect and run the packaged
   `scripts/provision-root.sh --controller-uid ACTUAL_UID --ack-shared-uid`.
   It copies a reviewed ARM runtime into a private root-owned version directory.
   It neither starts it nor enables autostart. Never guess the UID.
5. Start the printed fixed root launcher in a separate root shell. Verify the
   actual application jail can reach its UID-checked socket. If it cannot,
   stop here and design the narrow LS2 bridge using measured ACL/jail evidence;
   do not add blanket permissions or an arbitrary-command root API.
6. Run Probe, configure a trusted LAN server, and connect with dry run ON. Match
   the TV screen name in desktop Synergy. Check entry, leave, events, reconnect.
7. Only after that, explicitly approve plaintext and select real input. Verify
   keyboard layout, modifiers, click/scroll, Home timing, Alt+Tab and cursor
   drift in actual apps. Test unplug/reconnect and key release on disconnect.
8. Close/reopen the UI while the daemon runs. Test sleep/wake. Enable native
   autostart only after these pass. The helper refuses existing legacy hooks.

A writable uinput node is not evidence that the webOS shell accepts its devices.
No kernel modules, device nodes, system services or access rules are created.

## Rollback

The legacy rollback below belongs to the original migration. For a 0.4.1 trial,
follow current native release guidance to restore the accepted 0.4.0 app and
its matching private runtime; do not substitute this legacy-only route silently.

Stop native input through its CLI/UI and disable its managed boot hook. Terminate
the known native daemon process cleanly. Reinstall the retained 0.3.4 package
and restore its own reviewed startup route. Native state lives under
`/var/lib/webosbrew/synergy-native`; it does not overwrite `junction.conf` or
`junction-state.json`. Do not use broad process kills or wildcard deletion.

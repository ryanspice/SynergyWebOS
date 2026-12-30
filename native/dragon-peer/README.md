# Experimental Dragon peer

This development client supports attended Dragon enrollment, a bounded
presence session and an opt-in webOS keyboard and mouse receiver. It is
separate from the installed TV daemon and the Windows companion. The default
invocation only reads cluster information from a specified private address.
It has no legacy fallback, layout editor, audio transport or clipboard sync.

## Build and verify

Use Go 1.24 or newer. The module uses only the Go standard library. From the
checkout root on Linux or WSL, with the usual native build dependencies installed,
use a dedicated build directory.

```sh
build="$PWD/.ai/evidence/dragon-peer-host"
cmake -S native -B "$build" -G Ninja -DSYNERGY_BUILD_UI=OFF -DSYNERGY_DRAGON_PEER=ON
cmake --build "$build" --target dragon-peer synergy-dragon-input synergy-dragon-input-tests
TMPDIR=/tmp ctest --test-dir "$build" -R '^native-dragon-(peer|input)$' --output-on-failure
```

The option defaults to off. The executables stay outside the default build
and install. On WSL use a Linux filesystem for the temporary identities so
the test can enforce 0600 permissions. In a configured webOS ARM32 build use
the same option and build the first two targets with the **host** Go compiler
and the webOS C++ toolchain. CMake sets Linux ARMv7 with
software floating-point ABI and disables cgo. No binaries or runtime secrets
belong in the source tree or public app stage.

The tests use a synthetic primary, temporary test identities and loopback
HTTP/2. They check the approval sequence, key binding, certificate validation,
mutual TLS and profile reporting. The fixture shares protocol assumptions with
the client. Its success cannot establish compatibility with a vendor build.

## Operator controls

Give the primary's private IPv4 address and, when known, its expected hostname.
The hostname check catches mistakes. Trust still requires attended comparison.
For discovery alone use

```sh
"$build/synergy-dragon-peer" -primary "$PRIMARY_IP" -expect-primary "$PRIMARY_HOST"
```

Only for a separately authorized test, on a distinct host or network namespace,
append `-join "$UNUSED_TEST_NAME"`. Use an unused identity and keep both
comparison screens visible. Avoid simultaneous joins. Never reuse the PC, Book
or installed TV name. An ordinary join generates temporary keys. The primary
may retain an offline member after the test. Use the device mode below when
the TV should retain its own identity.

1. Check that Dragon shows the intended test name and the client shows the
   intended primary. Compare the complete codes locally. Never record the codes.
2. Only on an exact match, approve in Dragon and enter `MATCH` at the test
   terminal. A blank line cancels the comparison. An unexpected identity,
   missing code or mismatch calls for cancellation. The attempt expires after
   120 seconds. Interrupting the client ends only this process.
3. Check the separate outcomes for certificate verification, authenticated Ping
   and a matching participant report for the active profile. A missing report
   is inconclusive. A successful process exit confirms Ping only after a join.
   Neither Ping nor a profile report establishes keyboard or mouse sharing.

## Device identity on Linux

For an authorized TV enrollment, add `-save-device` to the attended join.
The operator must set `-expect-primary` and pass an empty, exclusively created
0600 regular file on descriptor 3. Open it inside a root-only directory on the
device before dropping privileges. Disable core dumps. Never redirect the
private file to the terminal, a pipe, a project directory or a workstation.
After both sides approve and the primary returns an issuance, the client
saves its two locally generated keys, the untrusted certificate bundle,
the compared primary fingerprint and the identity bindings. It syncs this
record before parsing the bundle so a format error is recoverable without
re-enrolling. Only a verified chain for the primary and both device keys
permits a receipt or an authenticated connection. The file uses filesystem
access controls and is not encrypted at rest. A populated file alone proves
neither that the identity is valid nor that the primary admits the member.

For a new process use `-resume "$DEVICE_NAME"` instead of the join and save
flags. Pass the same file read-only on descriptor 3. The hostname, cluster,
device name, exact primary certificate, both keys and certificate chains must
still match. A failed check never initiates pairing or replaces trust.
If an exchange stops after issuance, check the saved identity before retrying.
Do not delete or overwrite an existing identity.

## Resume and registration

Keep the peer unprivileged. On webOS the operator opens the identity files
before dropping privileges. Pass the same primary address and expected name
on every resume. Distinguish these operations when seeking approval.

* `-check-profile` reads the active profile, TV registration and relative screen
  position. The layout card dimensions describe the editor, not input pixels.
* `-renew-address` requests certificates for this member's current LAN address
  using the existing keys. Supply a different, new 0600 file on descriptor 4.
  Verify the new slot with a fresh resume before using it. Retain the original.
* `-online 30s` accepts only authenticated Ping from the primary on the TV LAN
  address at port 24801. Durations range from 5 seconds to one hour. A profile
  report can lag the initial connection. Look for reciprocal requests and a
  matching active membership.
* With at least ten seconds of presence, `-input register-new` creates a
  separate Core identity in an empty 0600 file on descriptor 4. It submits
  only the TV's public fingerprint if missing. For interrupted registration,
  `-input register-existing` reads that same key and may submit the missing
  fingerprint. Neither mode replaces a different fingerprint. `-input check`
  only verifies the saved registration, pinned TLS and Core greeting.
* `-register-display` is a separate, one-time write for a TV with **no**
  display record. It declares one 1920 × 1080 logical surface at 100 percent.
  Dragon may recalculate spacing when it sizes a card. Verify all existing
  screens and routes in Layout afterward. If a write reports an unexpected
  readback, inspect the current state before any further action. This client
  has no command for replacing the screen list or moving another device.

## Direct input

On the authorized TV use a protected operator-owned working directory with
the two verified binaries side by side. Never run alongside an existing TV
input receiver. Disable core dumps. Start with `--dry-run` while attended.
Even this mode can divert input from the primary during a crossing.

```sh
ulimit -c 0
./synergy-dragon-input --dry-run -primary "$PRIMARY_IP" -expect-primary "$PRIMARY_HOST" \
  -resume "$DEVICE_NAME" -online 5m -input session 3<"$IDENTITY" 4<"$INPUT_IDENTITY"
```

Only for a separately approved physical test, use `--live` with permission to
create the webOS virtual devices. The child executes `./synergy-dragon-peer`
without root privileges and passes the authenticated Core stream through a
private socketpair. The parent creates the devices, requests discovery on
webOS and drops root to UID/GID 99 before processing Core frames. The peer
requires the paired active profile, the expected TV fingerprint, the primary
Core certificate pin and the direct 1.8 greeting. It never negotiates a
classic 1.4 session. Language metadata, clipboard and screen-power messages
do not change TV settings. There is no gamepad bridge on this path.

Verify screen acknowledgement, pointer entry and return, visible movement
and the expected text once in a disposable field. Event counts alone cannot
prove what was visible. To stop, interrupt the foreground sink or send TERM
to **only its verified PID** on the TV. Check for child exit, disappearance
of both virtual devices and released buttons and keys. This operator stop is
separate from Pause, an edge switch, an app Stop control or stopping audio.
The sink signals its own child on setup failure or Stop, including a Stop
received while waiting for the peer to exit. Normal completion allows one
second for a clean exit. After TERM the sink allows 500 ms before escalating
to KILL and waits up to one more second to collect the child's exit status.
There is no automatic restart, permanent install or unattended renewal.

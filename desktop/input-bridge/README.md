# Synergy input bridge 0.4.2 stabilization candidate

This native companion adds focus-gated XInput forwarding to the 0.4.1 TV client.
It terminates mutually authenticated TLS from the TV, checks the permitted TV
certificate fingerprint, then connects to the existing Synergy server on IPv4
loopback. It does not modify or replace the installed Synergy service.

The ordinary Synergy keyboard/mouse stream is relayed. Controller state is added
only after CINN has been delivered and while both observed and delivered focus
agree. COUT cancels unsent controller state; the TV independently neutralizes
controls on leave, disconnect and its watchdog. Queues and backpressure waits
are bounded. Discrete button/connection edges are preserved in order; only
consecutive analog-only samples are coalesced, and aged non-authoritative
events are pruned rather than replayed. A full queue fails the session closed.

## Supported capture and limits

Windows uses the documented XInput API for up to four compatible pads. Standard
buttons, D-pad, sticks and separate triggers are forwarded. Y axes are converted
to Linux convention with saturating negation. Capture is paced at no more than
125 Hz while focused, with connected-state refreshes at least every 100 ms.

This does not hide the controller from PC games. Exclusive PC suppression,
non-XInput raw HID, gyro, touchpads, extra vendor controls and rumble return have
not been implemented. These are capability gaps, not claimed working features.
TV app recognition and physical-device behavior require separate acceptance.

The 0.4.1 candidate passed Linux/Windows compilation, 81 loopback conformance
checks and a 14-check actual-daemon/proxy/synthetic-Core smoke test. The 0.4.2
stabilization pass below adds focused host checks; the original 81-check suite
and the Windows build must be rerun in their own environments before release.
Test sources are under `tests/`; build and cleanup receipts are in the project
evidence lane. Queue saturation, timing under sustained backpressure, real
XInput hardware and physical TV operation remain separate gates. The relay caps
both queued payload bytes and allocation chunks.

## 0.4.2 stabilization pass

This pass addresses the transport and timing findings from the 0.4.1 source
review without changing the trust model or adding controller features:

- Windows listeners now use `SO_EXCLUSIVEADDRUSE` instead of `SO_REUSEADDR`, so
  another process cannot hijack the listening endpoint. Non-Windows keeps
  `SO_REUSEADDR`.
- Controller updates that have not started transmission are coalesced per slot.
  The newest analog state wins, while connection changes, neutral states and
  button releases stay authoritative. Sequence numbers are assigned only when
  a packet actually starts transmission.
- Losing focus no longer tears down the session during a backpressured TLS
  write. An in-flight controller packet keeps its original buffer until it
  completes; only unsent state is discarded. Transport progress, partial-frame
  progress and an overall transfer budget are tracked separately from input
  freshness, so a large but progressing transfer is not treated as stale.
  Each unfinished frame has a five-second stall limit and a 60-second total
  transfer limit in either direction. A read that finishes one frame and
  starts another gives the new frame its own transfer budget.
- The incremental frame limit now matches the protocol's 4 MiB maximum. The
  parser still retains only a 14-byte command head, not the payload.
- TLS writes wait for the readiness OpenSSL requested instead of retrying a
  backpressured socket each iteration. Session-end reasons carry terse error
  codes (for example `[FRAME]`, `[BACKPRESSURE]`, `[TLS]`).

The pure wire policy lives in `bridge_wire.hpp` and is covered by the
`bridge-wire-test` host target (`ctest`). The longer Python conformance suite in
`tests/` now checks a body above the old 1 MiB limit and focus loss with a held
button. `docs/decisions.md` records the deliberately deferred single-active-
session listener change (D-013).

## Build

### Short network interruptions

The bridge disables Nagle's algorithm on both TCP connections for prompt delivery
of small input and keepalive messages. A blocked write has five seconds to
progress while unfocused. During capture the limit stays at three seconds.
Closed sockets, TLS failures and invalid frames end the session immediately.
The listener stays available for the next authenticated connection.

On Windows, session endings are recorded in
`%LOCALAPPDATA%\DragonConnect\bridge-events.log` with UTC epoch seconds,
elapsed milliseconds and a categorized reason. The next record after 64 KiB
starts a fresh file. No packet payloads, addresses or command lines are logged.

### Quiet Windows sign-in

For Dragon Connect, place the Windows build's `dragon-bridge-start.exe` beside
`synergy-input-bridge.exe`. Change only the existing bridge Startup shortcut's
target to the launcher. Keep its arguments and working directory intact.
Use one shortcut. The launcher runs the sibling bridge without a console,
returns early failures for two seconds and exits. The bridge continues to
accept new sessions after a disconnect. It does not restart after process exit.

To restore console diagnostics at the next sign-in, point the same shortcut
back to the bridge. Avoid launching a second listener during a live session.
Run `ctest --test-dir .ai/evidence/input-041-proxy-win -C Release` to check
argument forwarding and console absence with an isolated test executable.

Use CMake, a C++20 compiler and OpenSSL 3 development libraries. Windows also uses
the system WinSock and XInput libraries; no capture driver is installed.

From the repository root, set the path to an OpenSSL 3 x64 development install
that matches your compiler and architecture, then build with MSVC:

```powershell
$opensslDir = 'C:/path/to/openssl-3-x64'
cmake -S desktop/input-bridge -B .ai/evidence/input-041-proxy-win -G "Visual Studio 17 2022" -A x64 "-DOPENSSL_ROOT_DIR=$opensslDir"
cmake --build .ai/evidence/input-041-proxy-win --config Release
```

Place the matching OpenSSL runtime DLLs beside the executable for a standalone
Windows bundle; retain the project MIT license and OpenSSL's Apache 2.0 license.
Never bundle pairing credentials. Linux builds are for loopback fixture testing:

```sh
cmake -S desktop/input-bridge -B .ai/evidence/input-041-proxy-host -DCMAKE_BUILD_TYPE=Release
cmake --build .ai/evidence/input-041-proxy-host
```

## Pairing and operation

Provision a private pairing CA and separate server/client certificates through
an explicit operator setup. Server certificate SAN must match the TV's expected
server identity; certificate EKUs must be serverAuth and clientAuth respectively.
Keep private keys protected. The TV additionally requires mode 0600 and daemon
ownership for all three pairing PEM files. No certificate-store installation or
real credential generation occurs during this source implementation.

Obtain the SHA-256 fingerprint of the permitted TV **public certificate's DER**
using a standard certificate tool. Pass exactly 64 hexadecimal characters.

```text
synergy-input-bridge --ca CA.pem --cert SERVER.pem --key SERVER.key --client-sha256 TV_CERT_DER_SHA256 --listen PRIVATE_PC_IPV4 --port 24801 --upstream-port 24800
```

Listen defaults to 127.0.0.1; exposing a private LAN address is explicit. Upstream
is always 127.0.0.1, not an arbitrary forwarding target. The TV uses the proxy's
private IP and port, with `input_bridge=true`, private `bridge_ca_file`,
`bridge_cert_file`, `bridge_key_file`, and `bridge_server_name` configuration.
There is no TLS-to-plaintext fallback. Direct classic mode remains available
when the bridge option is disabled. Upgrade the private TV daemon along with
the app before configuring new fields; leave the accepted 0.4.0 runtime retained.

### Authenticated Dragon upstream

For an isolated Dragon trial, add all three options to the bridge command:

```text
--upstream-cert DRAGON_CLIENT_CERT.pem --upstream-key DRAGON_CLIENT_KEY.pem --upstream-server-sha256 DRAGON_SERVER_CERT_DER_SHA256
```

Use a separate client certificate and private key for Dragon. Obtain and verify
the SHA-256 fingerprint of the Dragon server's public certificate locally
before starting the bridge, and enter its 64 hex digits without separators.
By default the bridge dials `127.0.0.1` upstream. If Dragon's Core listener is
bound to a host LAN or Tailscale address instead, add
`--upstream-host THAT_IPV4` (numeric IPv4 only); a non-loopback upstream is
accepted only when all three upstream TLS options are configured, and the
exact server pin still gates every connection.
Enable Synergy 1 compatibility in the disposable Dragon profile with encryption
and client certificate verification enabled. Add the TV client's exact
classic screen name in Dragon. When Dragon asks to accept the legacy client
certificate, compare it with the separate Dragon client certificate before
accepting. The bridge will use that same identity on the next connection.

The bridge checks the upstream server's exact certificate pin and validity
during TLS setup, before it presents the client certificate. A mismatched pin,
refused enrollment, or plaintext upstream ends the session. Set a new pin only
after verifying an intentional server certificate change. The existing TV-facing
CA, certificates, and pin remain a separate trust relationship.

TLS 1.2 and 1.3 are covered with a synthetic upstream requiring client
certificates. Live Dragon enrollment and physical input still need acceptance.

For Linux conformance tests only, `--fixture FILE` supplies up to four text rows:
`slot connected buttons lx ly rx ry lt rt`, using decimal numbers and the wire
coordinate convention. Fixture mode is restricted to loopback. Replace the
fixture atomically when changing it. An invalid fixture while outside focus is
not read; the test harness uses that property to verify capture gating. Windows
defaults to actual XInput capture when no fixture is specified.

The authoritative frame contract is
[`INPUT-BRIDGE-PROTOCOL.md`](../../native/docs/INPUT-BRIDGE-PROTOCOL.md). Passing
host or Windows builds does not establish controller functionality on the TV or
PC-side suppression. No tests, live input or deployment are implied by this README.

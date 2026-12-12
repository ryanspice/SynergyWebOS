# Security policy

## Scope

This repository contains a native TV app (`native/`), a retained 0.3.4 web app
(`app/`, migration source only) and configuration tooling for a **rooted LG
webOS TV** talking to a trusted classic Synergy server, optionally through the
Windows input companion. Relevant threats include:

- Leaked device credentials: the TV is reached over adb/SSH to a rooted device,
  and the PC holds per-device access material (for example webOS CLI keys
  under `%USERPROFILE%\.webos\` and any SSH key used for the device), all of
  which must stay out of the repo.
- Privileged input: real TV input requires a separately provisioned private
  root daemon and, on the tested firmware, a narrow LS2 control helper. The
  normally launched management UI does not elevate/provision them. Boot input
  is a separate opt-in action, not an automatic consequence of app installation.
- Network input: direct classic Synergy 1.4 is plaintext and needs explicit
  consent on a trusted private network. The optional companion verifies peers
  over mutual TLS on the TV-to-companion leg. The default classic upstream
  is loopback. An explicit numeric LAN upstream requires authenticated TLS
  with a separately enrolled client identity and a verified server pin.
  Failed verification ends the session. See [bridge trust](desktop/input-bridge/README.md#authenticated-dragon-upstream).
- The [development peer](native/dragon-peer/README.md) has separate identity
  and approval rules. Never approve a mismatched or ambiguous prompt.
  Device and input keys remain on the TV in separate private files. An
  authenticated management session alone does not authorize input. Check
  the active profile, certificate pins and exact receiver binaries. Use a
  protected working directory and retain a local way to stop the receiver.
  The [Windows receiver](desktop/dragon-tray/README.md) uses an independently
  authorized SSH route. Keep its operator settings and trust files private.
  Local pointer blocking is not an access-control boundary.
- Pairing/key exposure: keep checked private pairing material out of source,
  packages, reports and project archives; rotation/revocation and physical
  pairing acceptance remain explicit operator responsibilities.
- Handoff/input hijack: a misconfigured or broad handoff edge makes the TV
  take pointer control unexpectedly.
- Secrets in the repository or build artifacts.

Read [native security boundaries](native/docs/SECURITY.md),
[LS2 control integration](native/ls2/README.md) and the
[companion guide](desktop/input-bridge/README.md) for current limits.
`docs/security-model.md` describes retained legacy work, not the native default.

## Supported versions

The native TV candidate is 0.4.1; the Windows companion is independently
versioned at 0.4.2. A source tag, draft or host
check does not establish stable release or physical acceptance; consult the
[dated release notes](docs/release-notes-0.4.1.md). The support policy is the
latest published native release line; older tags are unsupported unless an
explicit exception is documented.

## Reporting a vulnerability

**Do not open a public issue for a security problem.**

Use GitHub's private vulnerability reporting **if available** on the repository
(**Security → Advisories → Report a vulnerability**). A fallback private contact
has not been documented here; ask the maintainer to establish a private channel
before sharing sensitive details. Do not substitute a public issue or claim
that private reporting is enabled without checking it.

Please include:

- Affected component (native UI/daemon/helper, companion, retained scripts or
  tooling) and exact version/commit/artifact.
- Steps to reproduce, or a minimal test case.
- Impact and required attacker position (LAN, local PC, TV root, ...).
- Any suggested fix.

Do **not** include working credentials, license keys, your own SSH/device keys,
or personal data in a report.

## What to expect

- Acknowledgement within a few days.
- A private discussion and a coordinated fix.
- Credit in the advisory unless you prefer to remain anonymous.

## For contributors

- Never commit secrets, device keys, webOS CLI key directories, `.env` files,
  signing certificates, Synergy bundles or license data. The optional
  pre-commit guard in [`.githooks/`](.githooks/) blocks common cases.
- Redact host IPs, machine names, usernames and logs before posting them
  publicly.
- If you believe a secret was committed, report it privately **immediately**
  and do not rewrite history in a public fork.

## Out of scope

- Vulnerabilities in Synergy 3, LG webOS or the Homebrew Channel themselves;
  report those to their respective vendors.
- Attacks that require the attacker to already have root on the TV or
  administrator rights on the PC.
- Issues that only exist in an unsupported local configuration.

## Safety of the live system

Contributions must not install, launch, reboot or reconfigure the TV, or
restart the Synergy core/service. Provide patches or scripts; the maintainer
applies them. See [`CONTRIBUTING.md`](CONTRIBUTING.md).

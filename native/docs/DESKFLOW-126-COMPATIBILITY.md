# Deskflow 1.26 repeat compatibility — rollout and rollback contract

Status: maintained host-verified operational contract for the default-off
`deskflow_126_repeat_compat` option. It does not establish live Dragon, TV,
uinput, physical-input, deployment, or release acceptance.

## Scope and invariants

`deskflow_126_repeat_compat` is a JSON boolean saved in the native runtime's
private `config.json`. It is **off by default** and is omitted from serialized
configuration while off. When on, the native client accepts a bounded
Deskflow/Dragon 1.26-style `DKRP` payload of exactly `16 + L` bytes, where
`0 <= L <= 32`; the length is a local project safety bound, not a protocol
limit. The option does not negotiate or advertise protocol 1.8, change
authentication or TLS, add server detection, or change input mapping.

Configuration remains strict in both old and new components. An older daemon
rejects the field when it is present, and an older UI rejects a new daemon's
saved configuration when the field is enabled. **Do not weaken unknown-field
validation to make mixed versions appear compatible.**

The native UI loads the complete saved configuration once and later saves its
complete local draft. It does not merge externally changed fields into that
draft. Consequently, an externally enabled value can be overwritten by a UI
instance that loaded the earlier false value. This batch does not add a
transactional configuration service, merge engine, generation counter, or UI
toggle.

## Supported upgrade and enable sequence

Use only the existing owner-authorized configuration mechanism. This sequence
does not authorize installation, deployment, or automatic enablement.

1. **Preserve the existing private configuration.** Keep the current daemon
   and UI configuration available in private, restricted storage before any
   component is changed. Do not copy credentials or private state into a
   repository, ticket, or public artifact.
2. **Keep compatibility disabled during the component upgrade.** Do not add the
   field to the saved configuration while old components are still running.
3. **Upgrade the native daemon and every status consumer.** Upgrade the native
   daemon and every UI, helper, diagnostic surface, or other component that
   parses the daemon's saved configuration before enabling the option. A
   daemon-only upgrade is not sufficient.
4. **Verify the upgraded set at default-off.** Confirm the new daemon loads the
   preserved configuration without a configuration error and that each upgraded
   status consumer opens successfully with the field absent.
5. **Close existing UI instances before an external enable.** This prevents a
   stale whole-configuration draft from later restoring false. Do not enable
   the option while an older UI is still running.
6. **Enable through the existing authorized mechanism.** Set
   `deskflow_126_repeat_compat` to `true`; do not add automatic enablement or
   server detection.
7. **Verify the saved value.** Confirm the daemon's saved configuration and
   private `config.json` contain the expected `true` value. A saved change does
   not replace an already active session.
8. **Explicitly Restart.** Use the existing explicit Restart lifecycle so the
   saved value becomes active. Do not silently replace a running session.
9. **Reopen the upgraded UI and verify Save.** Reopen an upgraded UI after the
   enable, confirm that it loaded the enabled value, perform an ordinary Save,
   and verify that the value remains true. If any UI was opened before the
   external enable, close and reload it rather than saving its stale draft.

## Supported disable and downgrade sequence

Downgrading a component while the compatibility field remains enabled is
**unsupported**. The old daemon will reject the persisted field, and an old UI
will reject the enabled saved configuration returned by the new daemon.

1. **Close stale UI instances.** Close every UI or status consumer that could
   hold an older whole-configuration draft.
2. **Disable using the new daemon.** Through the existing authorized
   configuration mechanism, set `deskflow_126_repeat_compat` to `false` while
   the new daemon is still available.
3. **Verify omission.** Confirm that the daemon's saved configuration and
   private `config.json` omit `deskflow_126_repeat_compat`. Presence of an
   explicit `false` is not sufficient for this rollback sequence.
4. **Stop through the supported lifecycle.** Stop the active session and then
   the new daemon using the existing supported Stop/daemon lifecycle.
5. **Only then downgrade.** Install or start the older daemon/UI components
   after the field is absent and the new daemon is stopped.
6. **Verify the older set.** Confirm that the old daemon reports no
   configuration error and that the old UI opens successfully with the
   resulting configuration.

## Owner-reviewed offline recovery

Use this procedure only when the new daemon is unavailable and the normal
disable/omit sequence cannot be completed. It is a manual recovery procedure,
not a general configuration repair service.

1. **Stop and confirm component state.** Do not run the new daemon or an old
   daemon concurrently. Record the exact component versions and the affected
   runtime path. Do not modify a real installed configuration during host
   testing.
2. **Preserve the original.** Before editing, copy the original configuration
   to private, restricted storage owned by the runtime owner, with restrictive
   permissions. Record its hash and retain it until the recovery is accepted.
   The backup must not be placed in source control or public storage.
3. **Review a copy.** Parse a copy of the configuration as JSON. Remove only
   the exact known key `deskflow_126_repeat_compat`. Preserve every other key
   and value. If any other unknown field is present, stop and escalate; do not
   delete it automatically.
4. **Validate for the intended older version.** Validate the reviewed copy with
   the intended older daemon and UI in an isolated disposable fixture. The
   older daemon must report no configuration error. A successful JSON parse is
   not proof that the older version accepts the configuration.
5. **Replace atomically with the original protections.** Install the reviewed
   copy using a same-directory temporary file, restrictive owner and mode,
   file `fsync`, atomic rename, and directory `fsync`. Preserve the runtime
   owner's ownership and restrictive permissions. Do not use a general-purpose
   editor that can silently rewrite or drop fields.
6. **Verify the old components.** Start the older daemon, confirm its
   configuration error is empty, and confirm the older UI opens successfully.
   Retain the private original until the owner accepts the recovery.

The repository contains no automatic repair daemon, no unknown-field deletion
rule, and no command that rewrites an installed runtime configuration.

## Host verification boundary

The repository lifecycle fixture
[`deskflow_126_lifecycle.py`](../tests/deskflow_126_lifecycle.py) exercises the
real daemon, real CLI, real client/session, and a synthetic TCP peer in dry-run
mode. It verifies the default-off/disabled close, malformed close, explicit
restart, accepted extended repeat, and bounded Stop behavior. It does not
contact Dragon, a TV, uinput, or a physical input device.

Mixed-version, safe downgrade, and offline-recovery evidence must use disposable
fixtures and actual old/new binaries. A passing host fixture does not replace
owner review of a real private runtime or physical acceptance.

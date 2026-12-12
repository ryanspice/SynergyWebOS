# Working on SynergyWebOS

Start with the [project overview](README.md), [current handoff](.thoughts/HANDOFF.md),
[0.4.1 input scope](native/docs/INPUT-0.4.1.md) and [verification record](native/docs/VERIFICATION.md).
Check the branch, worktree, dirty files and applicable evidence before changing anything.
Keep unrelated changes intact. A shared checkout can contain unpublished work from several people.

## Choose the component

| Work | Read first |
| --- | --- |
| Native TV input, C++20 UI, daemon and CLI | [Build](native/docs/BUILD.md), [security](native/docs/SECURITY.md), [LS2](native/ls2/README.md) |
| PC input bridge and XInput | [Companion](desktop/input-bridge/README.md), [wire protocol](native/docs/INPUT-BRIDGE-PROTOCOL.md) |
| Development-only Dragon enrollment | [Peer](native/dragon-peer/README.md), [candidate gates](docs/dragon-test-candidate.md) |
| Windows tray, edge controls and playback | [Dragon Controls](desktop/dragon-tray/README.md) |
| Build, packaging and verification | [Testing](TESTING.md), [release gates](docs/native-release.md), [native build](native/docs/BUILD.md) |
| TV or PC operations and pairing | [Operations](OPERATIONS.md), [TV record](native/docs/TV-EXECUTION.md), [security policy](SECURITY.md) |
| Brand, identity or scope | [App identity](native/appinfo.json), [notices](native/NOTICE.md), [decisions](docs/decisions.md), [intent](INTENT.md) |
| Retained web app and migration only | [App](app/README.md), [integration](app/INTEGRATION.md), [packaging](scripts/build/README.md), [old tests](docs/testing.md) |

## Preserve work and authority

- Follow [policy](POLICY.md). Keep one integration owner, inspect local diffs, and agree on disjoint paths. Use the smallest checks that cover the change. Retain first failures and hash the exact inputs for hardware claims.
- Keep the app ID and retained migration source. The removed dock, catalogue writes and generic launcher RPCs remain out of scope. [Gear settings](spikes/gear-settings/README.md) is read-only research.
- Put local intake, outputs, checks, demos and recovery under the owning project's ignored `.ai/{inbox,outbox,evidence,demos,archive}/`. Keep credentials and live settings in their tool-managed locations. Exclude private research, installer payloads, pairing material, personal information and backups from source and packages.
- Staging, commits, remote writes, signing, publication, credential operations and live changes each require applicable authority. Never restart the live input service or replace the installed TV app without maintainer approval. Old receipts and discovery grant no authority.

## Match claims to evidence

A native webOS executable can still speak the classic protocol. The packaged Dragon profile requires the bridge. The opt-in Go peer and C++ receiver use direct Dragon enrollment and input. Both stay out of the app install. Never substitute a compatibility session for a Dragon-native TV result.

Report host tests, package audits, network enrollment, active input and physical acceptance separately. The dated 0.4.0 pointer observation does not prove later builds or controllers. Keep README artwork labelled by origin. Pause, closing a window and blocking a crossing do not verify independent TV Stop. A live release needs an owner-attended test and a rehearsed restore of the app and private runtime.

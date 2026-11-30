# Native 0.4.1 candidate entry point

The owner explicitly requested the C++ homescreen/SkiFree foundation. Work on
`native/` for the TV runtime and `desktop/input-bridge/` for the companion. Read
`native/docs/INPUT-0.4.1.md`, `native/docs/VERIFICATION.md` and
`.thoughts/HANDOFF.md` first. The dated accepted 0.4.0 pointer build is a separate
baseline; its acceptance does not transfer to 0.4.1 controller/media behavior.
Do not label legacy packaging output a native build. Preserve the existing app
ID, retained migration source, real toolchain gates and dirty local work.
Past execution evidence grants no new provisioning, deployment or publication
authority; each new action needs its own approved scope.

The dock is removed. Do not restore its package, UI, catalog writing or generic
launcher RPCs. The gear-menu request is a bounded read-only spike under
`spikes/gear-settings/`, not authority to patch the TV. README screenshot/badge
claims must match the recorded host-only evidence.

---

# SynergyWebOS agent entry point

Working contract: one accountable owner per task; scoped approvals (stage/commit/push/credentials/publication need separate scope); discovery grants no authority; smallest-sufficient checks; preserve first failures; preserve unrelated dirty/untracked work.

Storage: project-local `.ai/` is the default work-product location (inbox/outbox/evidence/demos/examples/archive). No drive-level Temp/Downloads or other projects' folders. Protected ignored recovery copies are not publishable source or disposal authority. Native harness configuration and credentials stay tool-managed, never copied into project archives.

Find the relevant detail before acting:

| Task | Read first |
|---|---|
| Native build/package | `native/docs/BUILD.md`, `native/docs/INPUT-0.4.1.md` |
| Tests/verification | `TESTING.md`, `native/docs/VERIFICATION.md` |
| Repo hygiene/policy | `POLICY.md` |
| Operations/live apply | `OPERATIONS.md`, `.thoughts/HANDOFF.md`, `native/docs/TV-EXECUTION.md` |
| Native input/companion changes | `native/docs/INPUT-0.4.1.md`, `native/docs/INPUT-BRIDGE-PROTOCOL.md`, `desktop/input-bridge/README.md` |
| Security/pairing | `native/docs/SECURITY.md`, `native/ls2/README.md` |
| Brand/identity | `native/appinfo.json`, `native/NOTICE.md`, `docs/decisions.md` |
| Retained 0.3.4 migration work only | `app/README.md`, `app/INTEGRATION.md`, `scripts/build/README.md`, `docs/testing.md` |
| Decisions/exceptions | `docs/decisions.md` |

Detailed constraints live in the referenced files. Source code and current evidence win over old scans and proposed plans. `BRIEF.md` is historical October intake, not current ownership, dock or create/init authority. No secrets, backups, proprietary bundles or personal data in staged/tracked/published source. Do not restart the live Synergy core/service or redeploy the live client without maintainer approval.
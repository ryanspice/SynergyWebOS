> **Decision registry, not a current-status dashboard.** Early scaffold entries retain their dated 0.3.4 assumptions; D-011/D-012 remain operative native decisions unless explicitly superseded. Follow [the current README](../README.md) and [native input scope](../native/docs/INPUT-0.4.1.md) for current work. Historical create/init/rewrite/deploy instructions grant no new authority.

# Decisions and recorded exceptions

Oldest first. Each entry: id, date, decision, owner, review condition. Dated
corrections distinguish preserved original rationale from current guidance.

---

## D-001 — Licence: MIT (lead confirmation requested)

- **Date:** 2026-10-31
- **Context:** the repository is meant for GitHub and contains original code
  plus scripts. It does **not** include Synergy binaries, the webOS SDK or
  other proprietary material, so MIT only governs this project's original
  code.
- **Decision:** [MIT](../LICENSE), copyright Ryan Spice, year 2026.
- **Flag for the lead:** confirm MIT is acceptable. Alternatives if the brand
  or a future hosted service needs stronger patent language (Apache-2.0) or a
  copyleft choice (GPL-3.0). Changing the licence later is easy while no
  releases exist, harder after external contributions.
- **Owner:** lead.

## D-002 — Repository working title `synergy-tv` until brand is final

- **Date:** 2026-10-31
- **Context:** the branded name and app ID are owned by the app workstream
  (`app/BRAND.md`); the lead finalises the repo name.
- **Decision:** README title and docs say "synergy-tv (working title)" and
  point to `app/BRAND.md`. `synergy-tv` also collides conceptually with the
  vendor's "Synergy" trademark (see
  [`brand-and-licensing.md`](brand-and-licensing.md)), which is another reason
  to rename before publication.
- **Owner:** lead.
- **Review:** when `app/BRAND.md` is final. Rename checklist: README title,
  `docs/`, `.github/ISSUE_TEMPLATE/config.yml` URLs, app IDs and icon
  metadata, then the GitHub repository name and remote.

## D-003 — Do not use SvelteKit for the repository tooling; app toolchain is the app workstream's call

- **Date:** 2026-10-31
- **Context:** the standard prefers current stable SvelteKit 3.x for
  *SvelteKit applications*, TS and Svelte 5, static output where possible.
  This workstream produces only Markdown, YAML, a `.gitignore` and two small
  PowerShell scripts, so no Svelte toolchain applies here.
- **Decision:** repository tooling is plain PowerShell 7 (Windows) and YAML,
  no dependencies. The TV app's toolchain (Svelte 5 + TypeScript static build
  vs vanilla) is the app workstream's decision; if the TV Chromium engine
  cannot support it, that workstream records a dated exception here with the
  exact version, blocker and next gate.
- **Owner:** repo workstream; app exception owner = app workstream.

## D-004 — CI build job is conditional until the build pipeline lands

- **Date:** 2026-10-31
- **Context:** the build workstream (`scripts/build/`, `tests/`) has not yet
  produced entry points. A CI job calling a missing script would fail the repo
  from day one.
- **Decision:** `.github/workflows/ci.yml` always runs repository hygiene and
  docs-link checks. The `build-test` job runs only when
  `scripts/build/build.ps1` exists or a root manifest with a lockfile exists;
  then it runs on `windows-latest`. It is skipped — not faked or hidden — until
  the pipeline exists.
- **Owner:** repo workstream; the build workstream updates the commands if it
  chooses a different entry point.

## D-005 — Root GitHub location, no remote created

- **Date:** 2026-10-31
- **Context:** the parent drive and dev folders are not repositories. `synergy-tv`
  must be its own repository, not a subfolder of one. (The enclosing drive root
  does contain an unrelated bare-ish repository; it is not used or touched.)
- **Decision:** a fresh `git init -b main` in this folder. No remote, no push,
  no credentials used, no GitHub repository created (publication requires
  explicit authorisation). Verification: `git rev-parse --show-toplevel` returns
  this folder.
- **Owner:** lead (push).

## D-006 — Default branch `main`, conventional but short commit style

- **Date:** 2026-10-31
- **Decision:** branch `main`; commit subjects are imperative and ≤ 72
  characters, with an optional body. See `CONTRIBUTING.md`.

## D-007 — App ID retention

- **Date:** 2026-10-31
- **Context:** the previously installed prototype used the app ID
  `dev.hurrspice.synergywebos`; the source was later renamed to
  `dev.canopy.synergywebos` (commit `8779298`). Changing the ID means the TV
  treats the new package as a fresh install.
- **Decision:** app ID ownership belongs to `app/BRAND.md`. The repository
  workstream records only that the app ID must match `appinfo.json`, icons and
  the client install paths; a rename requires an uninstall/migration note in the
  release notes.
- **Owner:** app workstream / lead.

## D-008 — Initial commit scope: repo-owned root files only

- **Date:** 2026-10-31
- **Context:** several workstreams write into the same new folder. Committing
  their partially-created files from this workstream would violate file
  ownership, and `BRIEF.md` belongs to the lead.
- **Decision:** the initial commit stages only the repository-owned paths
  listed in [`github-setup.md`](github-setup.md#initial-commit-contents). All
  other folders and files (`BRIEF.md`, `app/`, `dock/`, `tools/`,
  `scripts/home/`, `scripts/build/`, `tests/`) remain untracked in the working
  tree for the lead to commit after integration. Nothing is deleted.
- **Owner:** lead (integration/final commit).
- **Review:** at integration. The lead may squash the initial history before
  the first push, since nothing has been published.

## D-009 — Attribution email: no private address required for publication

**Correction — 2026-11-21:** doing nothing or enabling GitHub email privacy does
not rewrite author/committer addresses already stored in commit objects. Set an
approved repository-local noreply identity for future commits if desired; any
historical rewrite needs separate authorization. The original issuance-time
options below are preserved, not instructions to execute against current history.
Source: [GitHub commit-email guidance](https://docs.github.com/en/account-and-profile/how-tos/email-preferences/setting-your-commit-email-address).

- **Date:** 2026-10-31
- **Context:** the initial commit used the machine's existing Git identity
  (a personal address). Git history records the email, so a public repository
  would expose it; but GitHub itself offers the same concept for an account
  (`<id>+<username>@users.noreply.github.com`) and a private no-reply address.
  The GitHub account is confirmed as `github.com/ryanspice` (read-only `gh`
  check), personal user account, with 27 private repositories; no
  `synergy-tv` repository exists yet.
- **Decision:** no action is required from the user for publication. Options,
  in order of preference if the address should stay private:
  1. (no action) let GitHub display the account-linked no-reply address;
  2. enable **Settings → Emails → Keep my email addresses private** on GitHub;
  3. amend the initial commit's author/committer email to the no-reply address
     **before** the first push (it is the only commit).
- **Owner:** lead (publication authority).
- **Review:** before the first public push; a private repo needs no change.

## D-010 — Licence metadata and GitHub Terms remain an account-owner decision

**Correction — 2026-11-21:** the original general OSI-license requirement below
is unsupported by the cited platform terms. MIT is the project's chosen license,
not a GitHub-imposed requirement inferred from Terms D.5/D.6. This corrects the
rationale without changing the project license or rewriting the dated record.
Source: [GitHub Terms](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service).

- **Date:** 2026-10-31
- **Context:** GitHub's Terms require public repositories containing "software"
  to be licensed under an OSI-approved licence, and the license-picker
  acceptance is tied to the account owner. MIT satisfies the requirement. No
  licence metadata is set from this workstream (it needs a push).
- **Decision:** MIT is the declared project licence. At repository creation the
  lead confirms it (or changes it deliberately and updates `LICENSE`, this file
  and `THIRD_PARTY_NOTICES.md` together).
- **Owner:** lead.
- **Review:** at repository creation.

## D-011 — Dock retirement in the native 0.4.0 rebuild

- **Date:** 2026-11-11
- **Context:** the native 0.4.0 rebuild carries a native
  Connection/Input/Handoff/Diagnostics UI. The owner removed the standalone
  dock, the native Apps page, the companion launch/catalog-write wiring and the
  generic launcher RPCs (`apps`, `launch`, `home`). Dock references in the
  retained 0.3.4 web app and its docs are historical only.
- **Decision:** the tracked `dock/` directory is removed from the repository;
  `docs/dock-review.md` is archived to `.ai/archive/dock-review-20261111.md`
  and removed from `docs/`. The dock must not be restored, and Home/Alt+Tab
  remain protocol-driven input shortcuts, not launcher APIs or UI.
- **Owner:** owner (native 0.4.0 handoff); lead reviews at integration.
- **Review:** before any release; reject changes that reintroduce `dock/`,
  dock wiring, the Apps page or the removed launcher RPCs.

## D-012 — Native 0.4.0 identity, legacy coexistence and first-boot migration

- **Date:** 2026-11-11
- **Context:** the pre-rename 0.3.4 web package was
  `dev.hurrspice.synergywebos`; the source was renamed to
  `dev.canopy.synergywebos` in commit `8779298`, and the native 0.4.0 candidate
  keeps that ID. On a TV that still has the hurrspice install, 0.4.0 installs as
  a **second app**, not an in-place upgrade. D-007's earlier wording implied the
  old ID was already canopy; that history is corrected there.
- **Decision:** 0.4.0 ships as `dev.canopy.synergywebos`. Release notes must
  state the possible hurrspice coexistence, require stopping/disabling the old
  client and its autostart before the first native boot, and give an explicit
  uninstall/rollback path. Never run two input daemons. Legacy settings are not
  imported automatically.
- **Owner:** lead/owner. **Review:** before the first native TV install and in
  the release notes.

## D-013 — Input bridge 0.4.2 stabilization scope and deferred listener multiplexing

- **Date:** 2026-11-22
- **Context:** a source review of the 0.4.1 desktop bridge found a Windows port
  reuse weakness, focus transitions that could close the session during a
  backpressured controller write, a 1 MiB frame cap below the protocol's 4 MiB
  maximum, over-aggressive freshness/frame deadlines, a listener blocked by a
  synchronous relay, and TLS readiness/coalescing/diagnostic gaps.
- **Decision:** the 0.4.2 stabilization pass fixes the port binding, controller
  coalescing and in-flight write stability, frame limit, timing policies, TLS
  write readiness and diagnostics, with focused host tests. A single active
  paired session and the synchronous relay are **retained deliberately** for
  this pass because the bridge serves one TV; the accept loop is not yet
  multiplexed with an active relay. Receiver-side controller neutralization on
  COUT/disconnect/watchdog remains part of the TV-side 0.4.1 contract and is
  covered here only by the bridge-side held-button focus-loss test.
- **Owner:** lead. **Review:** before a multiplexed or multi-client bridge is
  attempted; revisit if a second concurrent client is ever required.

## D-014 — Dragon-first product profiles; direct TLS gated on physical acceptance

- **Date:** 2026-12-09
- **Context:** the candidate proved live Dragon interoperability on hardware
  (TV → mTLS bridge → pinned-TLS enrolled-cert upstream → Dragon classic
  compatibility mode; owner accepted 2026-12-08). A multi-route plan review
  (Kimi Code harness, OpenRouter free, DeepSeek via TokenHarbor/TokenRouter;
  Numes and OpenCode-free legs unavailable on quota/capacity) verified the
  synthesis with corrections recorded in PLAN-ADDENDUM-ROUND2.
- **Decision:** Dragon becomes the primary product profile with backwards
  support for Synergy 3 / Deskflow / Barrier/Input Leap. Config gains a
  `product` preset field (absent = legacy/custom, omitted while unset so old
  daemons still read the config); presets apply only at profile creation;
  the Deskflow repeat flag stays default-off under every preset. Ship
  sequencing: proven content first as 0.4.2 (the v0.4.1 tag already exists
  and is not moved), transformation as 0.5.0. Bridge-proxied transport (A)
  remains the shipping default and is mandatory for controllers; direct
  TV→Dragon pinned TLS (B) becomes a supported opt-in only after its own
  enrollment + physical acceptance, and may become default only for new
  Dragon keyboard/mouse profiles via an explicit promotion act. No silent
  route/TLS fallback; invalid profile×transport combinations are rejected
  at validation. Enrollment is compare-don't-type with staged credentials
  and atomic activation; no typed-pin entry path in 0.5.0.
- **Owner:** owner-ratified (“go”, 2026-12-09) on lead synthesis.
  **Review:** at B-route physical acceptance (promotion decision) and before
  any persisted `transport` field replaces the derived model.

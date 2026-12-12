# Testing

## Principles
- Verify by the failures a change could introduce, not by line count.
- Prefer deterministic checks (parse, lint, type check, build, unit tests) before manual review or device testing.
- Reuse valid prior evidence and attribute it. Do not rerun unrelated suites.
- No test does not mean no verification. A docs change needs a readback, link check and diff review; a client change needs a recorded live test.
- Report status as PASS / FAIL / BLOCKED / NOT_RUN, with the command and inputs. Keep the first failure. A timeout or skipped check is never a pass.

## Repository-level checks
- Repo hygiene: `pwsh ./scripts/check-repo-guards.ps1` (CI: no flag = tracked files).
- Docs links: `pwsh ./scripts/check-docs-links.ps1`.
- Workflow syntax: `npx --yes yaml-lint .github/workflows/ci.yml .github/dependabot.yml` (optional).

## Build-level checks
- Native host: CMake + Ninja + CTest per `native/docs/BUILD.md`, including the
  core, integration and UI suites; ASan/UBSan in a separate build directory.
- Source bundle: `python native/tests/bundle_tests.py` (set `PYTHONUTF8=1` on
  Windows); gear-spike fixtures under `spikes/gear-settings/`.
- Legacy 0.3.4 web app (migration source only): `pwsh ./scripts/build/build.ps1`
  and `pwsh ./tests/lib/Run-Tests.ps1`. Do not label its IPK a native build.
- Target: ARM32 cross-build, `native/scripts/audit-stage.py`, then
  `ares-package`, using the verified SDK and a fresh stage. Dated 0.4.1
  ARM/package checks are recorded in `native/docs/INPUT-0.4.1.md`; those do not
  prove today's changed source, full target ABI/runtime closure or physical input.
- TV acceptance: install, UID/jail socket reachability, uinput, dry run, real
  input, Home/Alt+Tab, sleep/wake and rollback; record as manual evidence.

## Manual TV/PC acceptance
Use `native/docs/INPUT-0.4.1.md`, `native/docs/TV-EXECUTION.md` and
`docs/native-release.md` for current native acceptance and rollback boundaries.
`docs/native-tv-runbook.md` retains the initial 0.4.0 procedure;
`docs/testing.md` is legacy 0.3.4 guidance, not a dock requirement for native work.

Pairing, app and private-daemon upgrade, physical media/controllers/buttons,
focus-leave/disconnect/Stop release, PC-side exclusivity, runtime/ABI loading,
sleep/wake/boot and app-plus-private-runtime rollback need exact-artifact evidence.
These cannot run in CI. Record date, versions, TV model/webOS version, source
commit and artifact hashes; keep private device evidence project-local, not
committed. Installing the UI or passing loopback checks does not close these gates.
## Review a combined working copy

From the checkout root, use PowerShell 7. Include new files before staging.
The ordinary no-flag checks still use tracked paths. Inspect ignored output
and the explicit list of source files separately.

```powershell
pwsh -NoProfile -File scripts/check-repo-guards.ps1 -IncludeUntracked
pwsh -NoProfile -File scripts/check-docs-links.ps1 -IncludeUntracked
git diff --check
```

Use [the peer fixtures](native/dragon-peer/README.md) or run `go test ./...` from
`native/dragon-peer` with Go 1.24 or newer. Use [Windows tray checks](desktop/dragon-tray/README.md)
with a Windows .NET 8 SDK. These are isolated checks. A rendered flyout does
not establish live audio, pointer delivery or pairing. For Linux and Windows
companion tests follow [the CI commands](.github/workflows/ci.yml). Use the
UI-off sanitizer build in [BUILD.md](native/docs/BUILD.md) with leak detection
and the pinned LS2 fixture options for the full native suite.

## Historical gate evidence

These totals belong to the D0-B3 development snapshot. Rerun applicable gates
and record the discovered inventory for any changed source.


The maintained native TV version is 0.4.1 (package/CMake). The desktop input
companion is versioned separately as 0.4.2; its output is not a native build,
and companion-only changes do not bump the native version.

| Gate | Command / CI job | Evidence | Status |
|---|---|---|---|
| Repo hygiene, docs links | `pwsh scripts/check-repo-guards.ps1`, `pwsh scripts/check-docs-links.ps1` | CI "Repo hygiene + docs links" | local verified; hosted CI pending for this candidate |
| Native strict Release (D0-B3 snapshot) | CMake + Ninja + CTest, `-DCMAKE_BUILD_TYPE=Release -DSYNERGY_STRICT=ON` | fresh WSL build, 35/35 CTest | local verified; hosted CI pending for this candidate |
| Native canonical ASan/UBSan (D0-B3 snapshot) | CMake + Ninja + CTest, `-DCMAKE_BUILD_TYPE=Debug -DSYNERGY_STRICT=ON -DSYNERGY_SANITIZE=ON -DSYNERGY_BUILD_UI=OFF`, `ASAN_OPTIONS=detect_leaks=1` | fresh WSL build, 34/34 CTest with the UI excluded | local verified; hosted CI pending for this candidate |
| Native core | `synergy-tests` in strict Release and canonical ASan/UBSan | 407 assertions plus 2,000 malformed-packet cases in both builds | local verified |
| Extra UI-on sanitizer investigation | separate Debug build with `SYNERGY_BUILD_UI=ON`, `ASAN_OPTIONS=detect_leaks=1` | candidate and untouched baseline `c7bfdef` both reproduce the same 1,032-byte `libdbus` leak | baseline-reproduced; not the canonical gate |
| i18n catalog validity and locale round-trip | `native/tests/core_tests.cpp` within native CTest | CI "Native 0.4.1 (Linux host)" | included in the current local CTest gate |
| Bridge unit tests | `ctest --test-dir desktop/input-bridge/build/ci` | CI "Desktop input bridge (Linux fixtures)" | local verified; hosted CI pending for this candidate |
| Bridge synthetic mTLS loopback | `python3 desktop/input-bridge/tests/proxy_loopback.py desktop/input-bridge/build/ci/synergy-input-bridge` | same CI job | local verified |
| Native + bridge end-to-end | `python3 desktop/input-bridge/tests/native_proxy_e2e.py desktop/input-bridge/build/ci/synergy-input-bridge native/build/ci/synergy-daemon native/build/ci/synergy-tvctl` | CI "Native 0.4.1 (Linux host)" | local verified |
| Deskflow 1.26 repeat lifecycle | `ctest -R native-deskflow-126-lifecycle` | 72 dry-run production-path checks, including real CLI Restart/Stop and observable deferred-repeat cancellation | local verified on candidate |
| MSVC x64 companion build | VS 2022 + vcpkg OpenSSL 3, `ctest -C Release` | CI "Desktop input bridge (MSVC x64)" | CI verified |
| Legacy 0.3.4 web app | `scripts/build/build.ps1`, `tests/lib/Run-Tests.ps1` | CI "Legacy web build + test" | CI verified (migration source only) |
| Target ARM32 / IPK | cross-build, `audit-stage.py`, `ares-package` | dated 0.4.1 record in `native/docs/INPUT-0.4.1.md` | DATED - not re-run for current source |
| TV physical acceptance | manual runbook | `native/docs/TV-EXECUTION.md`, `native/docs/INPUT-0.4.1.md` | PENDING owner |
| Windows XInput hardware | companion with a real controller | none | PENDING owner |

The D0-B2 independent-review snapshot on baseline `c7bfdef` recorded 16/16
strict Release CTest and 15/15 canonical UI-off ASan/UBSan CTest. The current
D0-B3 candidate is rebased onto `origin/main` `c2ee281`, which adds the 19
recovery cases, so its fresh totals are 35/35 strict Release and 34/34 canonical
UI-off ASan/UBSan. These are different dated test inventories; the older
16/16 and 15/15 acceptance records are not rewritten.

The native catalog in `native/src/i18n.cpp` is the single source of truth for
translated UI strings; `catalog_valid()` and locale round-trip tests run in
native CTest. The legacy `app/` catalog checker is orphaned with that migration
source; its fate is an owner decision, not a CI gate.

Review-identified open follow-ups are recorded in `native/docs/VERIFICATION.md`
(TLS unit tests, UI sanitizers, sustained mixed traffic, reconnect/LS2/platform
cancellation) and `docs/ROADMAP.md`. None weakens strict warnings or the
fail-closed ingress budgets.

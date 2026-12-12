# Contributing to SynergyWebOS

Thanks for looking. This is a small, personal, TV-first project; contributions
are welcome as focused issues or pull requests.

## Ground rules

1. **Small, reviewable changes.** One concern per pull request. Keep unrelated
   reformatting out of functional changes.
2. **No secrets, ever.** Never commit `.env` files, tokens, license keys, SSH/ADB
   keys, signing certificates, device credentials, Synergy bundles, `backups/`
   or personal captures. See [`SECURITY.md`](SECURITY.md). The optional
   pre-commit guard in [`.githooks/`](.githooks/) blocks the common cases; do
   not bypass it (`--no-verify`) without a written reason in the PR.
3. **Stage explicit paths.** Do not use `git add -A` / `git add .` in this
   repository; it can pick up local evidence, backups or generated output.
4. **No live-device changes in review.** Do not install, launch, reboot or
   reconfigure the TV, or restart the Synergy core/service, as part of a
   contribution. Produce the script or patch; the maintainer applies it.
5. **No third-party home-screen dependency.** The native app and home path
   must not depend on a third-party launcher. The dock, Apps page and generic
   launcher RPCs are retired; do not restore them.
6. **Proprietary software is used, not shipped.** Do not add Synergy
   installers, `.asar` bundles, license data or any other Symless/LG-proprietary
   artifact. See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

## Development setup

```powershell
git clone <repo-url> SynergyWebOS
cd SynergyWebOS
git config core.hooksPath .githooks   # optional local guard
```

Read [native BUILD](native/docs/BUILD.md) and [TESTING](TESTING.md) before
selecting the existing WSL distribution, dependencies and fresh build/evidence
paths. Native development uses CMake/Ninja/CTest; the Windows wrapper is
`native/scripts/Build-Desktop.ps1`. Do not reuse a moved CMake cache or install
dependencies as an incidental review action. ARM packaging requires the actual
verified SDK and separately audited runtime, not a host binary.

Code style follows [`.editorconfig`](.editorconfig) and [`.gitattributes`](.gitattributes):
UTF-8 and LF in the repository; match the surrounding source conventions.

### Coding standards for this project

- The maintained TV runtime is C++20/SDL2/raw GLES2/FreeType under `native/`;
  the companion is under `desktop/input-bridge/`. Keep input/protocol, control
  and UI responsibilities separate and dependencies lean.
- The native TV runtime does not use Chromium, Svelte, Python or Node. Python
  and Node may be host test/audit tools, not runtime dependencies on the TV.
- Keep network parsing, input release, bounded work and explicit privilege/pairing
  boundaries covered by the owning native tests. See
  [focused input scope](native/docs/INPUT-0.4.1.md).

### Retained 0.3.4 web-source work only

`app/` and `scripts/build/` are migration history, not the native release path.
Its existing test entry is `pwsh ./tests/lib/Run-Tests.ps1`; read the owning
legacy instructions before using `scripts/build/build.ps1`.
Where an authorized web component uses a framework, prefer TypeScript/Svelte 5
runes and static output; SvelteKit applications target compatible stable 3.x.
Record dated compatibility exceptions in [decisions](docs/decisions.md), with
exact version, owner, blocker and next gate. Do not force dependencies or treat
these conditional web standards as the native SDL implementation.

## Verification

Every change gets the smallest verification that can catch the failures it
could introduce. The minimum for a pull request is:

| Change | Minimum |
| --- | --- |
| Docs / config / templates | Read back the changed files, check links/targets, inspect the diff. |
| Scripts / tooling | Syntax check (e.g. `pwsh -NoProfile -Command "[ScriptBlock]::Create(...)"` / `node --check`), plus a dry run or fixture where one exists. |
| Native UI | Strict host build and affected actual SDL/GLES UI checks; density/focus/layout gates as appropriate. |
| Retained web UI | Owning static/build/fixture checks; separately coordinated browser/TV acceptance when required. |
| Packaging | Exact-source reproducible build, stage/payload/mode audit and artifact hash; host output is not an ARM package. |
| Anything touching the client, input or home path | Static contract check **and** a recorded manual TV/PC acceptance test by the maintainer. |

Statuses are reported explicitly as **PASS / FAIL / BLOCKED / NOT_RUN**, with the
command and inputs. Never hide a failed or unrun required check. Live-device
evidence can only be supplied by the maintainer; PRs should say which live
checks remain.

## Pull request checklist

- [ ] Change is scoped to the affected area and keeps unrelated work intact.
- [ ] No secret, backup, license, proprietary binary or personal data added.
- [ ] Documentation updated for user-visible behaviour or config changes.
- [ ] Relevant checks recorded (command, result) in the PR description.
- [ ] Live-device steps listed for the maintainer if applicable.

## Commit messages

Short imperative subject (≤ 72 chars), optional body explaining *why*. Examples:

```
Add webOS package build script
Fix input release on disconnect
docs: clarify native release gates
```

## Reporting bugs

Use the **Bug report** issue template. Include the app version, TV model and
webOS version, PC OS, Synergy version, and redacted log excerpts. **Redact host
IPs, machine names, usernames and license data** before posting logs in public
issues. Security issues go through [`SECURITY.md`](SECURITY.md), never a public
issue.

## License of contributions

Unless you state otherwise, contributions are licensed under the project's
[MIT license](LICENSE) (inbound = outbound). By submitting a pull request you
confirm you have the right to license the contribution under those terms.

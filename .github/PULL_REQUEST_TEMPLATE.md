## Summary

<!-- What changed and why. One concern per PR. -->

## Component

- [ ] Native TV app, daemon or LS2 (native/)
- [ ] Desktop input bridge (desktop/input-bridge/)
- [ ] Windows controls (desktop/dragon-tray/)
- [ ] Development peer (native/dragon-peer/)
- [ ] Retained web app (app/)
- [ ] Synergy tooling (`tools/synergy/`)
- [ ] Home-key scripts (`scripts/home/`)
- [ ] Build / tests (`scripts/build/`, `tests/`)
- [ ] Repository / docs / CI

## Checklist

- [ ] Change is scoped to the affected area; unrelated work preserved.
- [ ] No secret, backup, license key, proprietary Synergy bundle or personal data added.
- [ ] `pwsh ./scripts/check-repo-guards.ps1 -Staged` passes (or hooks are enabled).
- [ ] `pwsh ./scripts/check-docs-links.ps1` passes when docs changed.
- [ ] Documentation updated for user-visible behaviour or config.
- [ ] Live-device steps listed below if the change touches the client, input, home path or TV app.

## Checks run

<!-- Command, result (PASS/FAIL/BLOCKED/NOT_RUN). Do not hide failed or unrun checks. -->

```
```

## Live TV/PC acceptance required by maintainer

<!-- Separate synthetic checks, peer enrollment, real input, independent Stop and recovery. State what remains untested. -->

## Risks / limitations

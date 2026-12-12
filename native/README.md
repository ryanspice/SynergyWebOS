# SynergyWebOS native client

The TV package declares **0.4.1**. Use [build instructions](docs/BUILD.md)
for Linux host checks and ARM32 packaging. Installing the app alone cannot
provision the privileged input daemon or the [LS2 helper](ls2/README.md).

See [input scope](docs/INPUT-0.4.1.md), [security](docs/SECURITY.md),
[verification](docs/VERIFICATION.md) and the [dated TV record](docs/TV-EXECUTION.md).
The older 0.4.0 pointer trial, the authenticated bridge trial and the direct
Dragon pointer trial cover different builds. The [experimental Go peer and
C++ receiver](dragon-peer/README.md) stay outside the app install.

[Project overview](../README.md) and [Dragon test plan](../docs/dragon-test-candidate.md).

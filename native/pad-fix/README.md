# TV-wide controller drift fix (draft, not installed)

For Xbox pads paired by Bluetooth directly to the TV. `spice-pad-fix run` (root)
takes over the pad, applies dead zones, and gives every app one corrected pad.
It closes the original evdev, js and hidraw nodes to apps while running and
restores them when stopped or when the pad leaves.

- Settings: `/var/lib/spice-pad-fix.cfg`, four percentages: left X, left Y,
  right X, right Y. Without the file: `10 65 10 10`. Re-read while running.
- The 65% covers the measured left-stick rest value (-18951, 58%). It costs fine
  control on that axis; full travel still reaches full output.
- Rumble is not forwarded.
- Pads forwarded from the PC are left alone. The input bridge corrects those
  using `%LOCALAPPDATA%\DragonConnect\controllers.cfg`.
- An app that opened the pad before the service did keeps its original handle
  (hidraw) until the pad or the app restarts.

Checks: `spice-pad-fix check`, and `tv_test.py` as root on the TV, which uses a
synthetic Bluetooth pad. A run with a real pad, and with the native players that
read it through hidraw, is still required before installing a boot hook.

# Intent

SynergyWebOS is a native, TV-first Synergy client for LG webOS televisions: a
C++20 SDL2/GLES2 app that brings a desktop keyboard and mouse to the TV over the
classic Synergy 1.4 protocol, with explicit local root provisioning.

Goals:
- Native **Connection / Input / Handoff / Diagnostics** UI; no browser, Python or
  Node runtime on the TV.
- Keyboard, pointer, Home and Alt+Tab handling from a separate input daemon that
  can outlive the UI.
- Optional mutually authenticated PC companion transport with focus-gated XInput
  forwarding; physical controller/media support and PC suppression remain separate
  acceptance/capability limits, not universal USB/HID tunnelling.
- Preserve the supported absolute-pointer path and its dated 0.4.0 acceptance
  separately from new 0.4.1 input and lifecycle gates.
- No dock, Apps page or generic launcher RPC (owner decision D-011). Home and
  Alt+Tab are protocol-driven input shortcuts, not launcher APIs.
- A tiny PC-side handoff corner with a configurable delay; the TV app stores a
  local handoff reference and never edits the Windows Synergy server.
- Keep the 0.3.4 web app as migration and rollback source, not the native runtime.
- Reproducible host build and honest, separate ARM/TV verification.

Non-goals: no proprietary Synergy binaries or SDK/credential redistribution,
proprietary Synergy TLS negotiation, clipboard, cloud discovery, file transfer,
universal USB/HID tunnelling, or push/publication without explicit authorization.
The project's optional mTLS bridge is not proprietary Synergy TLS support.

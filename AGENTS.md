# Working on Affect Route Studio

Read [HANDOFF.md](HANDOFF.md) for the current implementation, the data inputs, and the last verified render before making changes. [Training/va_curve/README.md](Training/va_curve/README.md) documents the layered renderer and its analysis commands.

The layered mode uses locally packed resources under `Assets/Resources/AffectToolkit/Layered`. Its source recordings live under the separate `AffectRouteData` directory. Keep generated PCM, researcher exports, and local Unity recovery files out of commits. The standalone builds already in the repository represent an earlier release. Build the current Unity project when verifying changes to the layered mode.

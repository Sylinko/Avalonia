# Build the three Sylinko Avalonia packages

Use the .NET SDK pinned by `global.json`. The release identity in `build/SylinkoRelease.props` selects upstream **12.2.2** and package revision **12.2.2.999-sylinko.1** for `Avalonia`, `Avalonia.Native`, and `Avalonia.Win32`. Assemblies retain upstream **12.2.2.0** and the upstream signing key. Increment the `sylinko.N` revision for a new fork release; never replace published bytes.

## Local builds

```powershell
# Windows or Linux: main package, color regressions, and collectible regressions.
pwsh -File scripts/sylinko/build-avalonia-package.ps1

# Windows: backend contract regressions, packaging, Automation merge, and ref assemblies.
pwsh -File scripts/sylinko/build-win32-package.ps1
```

On a macOS host with Xcode and PowerShell:

```sh
bash scripts/sylinko/build-native-package.sh
```

Outputs are `artifacts/sylinko-avalonia`, `artifacts/sylinko-win32`, and `artifacts/sylinko-native`. Each contains the nupkg, snupkg, and provenance JSON. Repeated unpublished builds must be consumed through a fresh isolated cache, not the global package cache. A Windows-only managed Native build does not produce a distributable Native package; do not substitute a dylib from an older release.

The main package retains the official `Avalonia.Remote.Protocol` dependency. Native and Win32 require the matching fork revision of Avalonia. Win32 includes `Avalonia.Win32.Automation`; the intermediate package must not escape into the published dependency graph.

## One workflow, one release set

`.github/workflows/sylinko-avalonia.yml` builds the main package on Linux, Win32 on Windows, and Native on macOS from the same commit. It validates package identity, framework assets, assembly versions, platform contracts, dependency sets, and provenance before publication. Avalonia owns its upstream-aligned version policy in the release manifest and verification script; it does not use the shared date-version action. The default is build-only. For a version-only repack of already verified sources, `skip_tests=true` skips managed regression suites but retains package/provenance validation. `publish=true` uses `Sylinko/nuget-feed@v1` to create one `nuget/avalonia-fork/<version>` release and one feed PR. `reuse_existing_release=true` requires publication mode and validates the complete existing package set before retrying the PR without rebuilding.

Register `bucket/avalonia.win32/package.yml` in the feed before the first Win32 publication, with the same original-ID exception as Avalonia and Native. Registration does not publish a version. Production versions must come from reviewed commits; local dirty builds are marked and rejected by the publication verification step.

If the release assets already exist but the feed PR has not merged, retry with `publish=true` and `reuse_existing_release=true`. The current feed action can overwrite existing assets on a normal publication retry; do not rebuild and republish the same version. After the feed PR has merged, retry only the feed deployment if deployment failed. Changed package contents require a new `sylinko.N` revision for all three packages.

## Windows contracts

`Avalonia.Win32.Interop` owns `IWindowCompositionFeature`, `IWindowCompositionRenderer`, and `IWindowInputFeature`. Consume them through `Window.PlatformImpl`; no Everywhere or MonoMod dependency is present in the backend.

Custom rendering, clip updates, and renderer unregistration use the existing composition transaction lock. Unregistering waits for in-flight rendering and releases resources before the application destroys the renderer's HWND. Surface recreation keeps the registration. The renderer must not synchronously dispatch to the UI thread or close the borrowed compositor. The original window behavior remains unchanged until custom-frame or input features are configured.

The migrated IMM32 fix suppresses consumed result flags before DefWindowProc, preventing duplicate text on Shift/keyup commits while preserving preedit flags. The DirectComposition clip uses the existing MicroCom generator and native COM overload slot order; no new NuGet dependency is required.

A configured custom corner radius keeps standard extended-frame metrics (restored windows keep left, right, and bottom resize borders outside the client area, and `ClientRectToWindowRect` no longer returns the unmodified client rectangle). `ExtendClientArea` selects `DWMNCRP_DISABLED` when a custom frame is active, and arranged windows drop hit-test resize bands on work-area edges that have no non-client inset. Arranged-state `WM_NCCALCSIZE` and UxTheme policy remain application-owned.

## Premultiplied color interpolation

Color/brush transitions, color/solid-brush keyframes, and RGB Composition interpolation share linear-sRGB premultiplied-alpha interpolation. Transparent hidden RGB no longer tints fades. Exact endpoints retain their original value; an interior zero-alpha result is transparent black. Easing overshoot saturates channels instead of wrapping byte values.

Ordinary color animators retain their opaque interpolation result. Composition RGB previously interpolated encoded bytes, so its opaque midpoint intentionally changes: black to white now yields `#FFBCBCBC` rather than `#FF7F7F7F`. HSL interpolation is unchanged. The regression suite covers both reported fades, fade-out, unequal alpha, opaque colors, endpoints, overshoot, and actual ColorTransition/BrushTransition entry points.

## Upgrade checks

Rebase the patch series onto the next upstream tag and update the shared release identity. Inspect changes to retention/ALC roots, collection notifications, native panel factories, IMM32 handling, and composition resource lifetimes. Run the existing collectible suite, affected Controls tests, color regressions, and Windows contract tests (including direct native rectangle-clip calls). On macOS, verify ordinary and passive panels, popup focus, IME, hide/reuse, and fullscreen spaces with the newly built managed/native pair. Validate the application against the final packages before opting into publication.

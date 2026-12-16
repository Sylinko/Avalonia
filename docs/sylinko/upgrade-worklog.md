# Avalonia 12.2.2 local migration

- Work is based on upstream tag `12.2.2` (`544998eebf83ef4682b3201b40118a5554f9a69d`) on branch `sylinko/12.2.2`; the original `sylinko/12.2.1` branch is retained. This session did not push or publish; the maintainer pushes the reviewed branch for the unified workflow.
- Cherry-picked the 3 fork commits (`f82550b9cd..c5363164b8`). Only two macOS native files conflicted:
  - `native/Avalonia.Native/src/OSX/WindowImpl.mm`: retained panel `NSWindowCollectionBehaviorFullScreenAuxiliary` handling while delegating standard full-screen collection behavior to upstream `UpdateFullScreenCollectionBehavior()`.
  - `native/Avalonia.Native/src/OSX/main.mm`: kept upstream `os_unfair_lock _dispatcherLock` / `UnfairLockGuard` along with the fork `AvaloniaNative` class inheritance (`MicroComImpl<IAvaloniaNativeFactory>`, `MicroComImpl<IAvnPanelFactory>`).
- macOS native compilation and desktop acceptance were NOT validated in this Windows session (requires a macOS host).
- Everywhere validation uses local `12.2.2.999-sylinko.1` main and Win32 packages with a temporary official `Avalonia.Native` `12.2.2` override until Mac packaging is available.
- Custom-frame Win32 resize fix: `ClientRectToWindowRect` retains standard extended-frame metrics, `ExtendClientArea` keeps `DWMNCRP_DISABLED` when custom corner radius is configured, and `HitTestNCA` excludes work-area resize bands for arranged windows without non-client insets.

## Local evidence

- Main (`Avalonia.12.2.2.999-sylinko.1`) and Win32 (`Avalonia.Win32.12.2.2.999-sylinko.1`) `nupkg`/`snupkg` builds and package checks passed.
- Color regressions (`PremultipliedColorTests`): 11/11 passed; collectible regressions (`Avalonia.CollectibleTests`): 13/13 passed; Win32 contracts (`CustomWindowFeatureTests`): 5/5 passed (including the custom-frame `ClientRectToWindowRect` regression).
- `Everywhere.Windows` Release build passed against the final local `12.2.2.999-sylinko.1` main/Win32 packages (`packages-2`) and official `Avalonia.Native` `12.2.2`; `Everywhere.Windows.Tests`: 24/24 passed.
- `Everywhere.Core.Tests` (Headless; does not reference `Avalonia.Win32`) had 13 failures in the full run (1330 passed, 2 skipped): the same 10 pre-existing/environment failures (2 stale UI expectations in `ChatInputTests` / `ChatMarkdownPresentationTests` confirmed failing identically on `12.2.1`, 6 cloud OAuth configuration/timeout failures, `GenerationApprovalTests` missing builder, `ModDevHostTests` unbuilt/unpacked precondition) plus 3 order/GC-dependent tests (`PendingInputs_WhenRestarted_RestoresPausedQueueAndPreservesLegacyThreeElementSnapshot`, `BackgroundLanguageChange_NotifiesDynamicBindingsOnUiThread`, `JsonLocaleKey_BackgroundLanguageChange_NotifiesOnUiThread`) that passed 3/3 in isolation.

## Previous: Avalonia 12.2.1 local migration

- Work is based on upstream tag 12.2.1 on codex/avalonia-12.2.1; the original sylinko/12.2.0 branch is retained. No publication or push is authorized.
- Reapplied the existing fork diff. Upstream introduced the same collection-notification state as the fork: retain upstream IsCollectionChanging and one counter, plus the fork exception-unwind handling and deferred-scroll guard. Conflicts were limited to ItemsSourceView and ItemsPresenter.
- Color transitions and RGB Composition animations now share premultiplied linear-sRGB interpolation. Composition previously interpolated encoded bytes: its opaque midpoints now intentionally match ColorTransition rather than the old encoded-space result. HSL interpolation is unchanged.
- Everywhere changes were made after advance notice in an isolated worktree at D:/Source/.codex-worktrees/Everywhere-avalonia-12.2.1 (baseline 4b00b61d). The concurrent original checkout and its outputs were not modified; its existing NuGet cache was reused read-only.
- macOS native compilation and desktop acceptance require a macOS host; do not reuse an old dylib as a 12.2.1 validation result.

## Local evidence

- Main and Win32 12.2.1.1 nupkg/snupkg builds and package checks passed. Native
  managed net8.0/net10.0 build passed with zero warnings/errors.
- Color regressions: 11 passed; collectible regressions: 13 passed; affected
  ItemsSourceView/SelectingItemsControl/ListBox virtualization regressions: 474 passed;
  Win32 composition/input/IMM/native clip contracts: 4 passed.
- Everywhere Windows Debug build passed against local main/Win32 packages, with
  an external test-only override to official Native 12.2.1 until Mac packaging is
  available. All production pins remain 12.2.1.1. Offline Mod SDK regression passed.
- The consumer now automatically seeds all 12 private packages during restore.
  Six cache regression groups passed, including private precedence, missing/incorrect-source
  rejection, strict no-restore behavior, and static-graph/solution restore. The latest
  consumer inventory directly reuses 147 ordinary package entries from the shared fallback.
- Bash/PowerShell syntax and unified workflow YAML checks passed. Main script paths
  now use forward slashes for the Linux matrix job. Real GitHub jobs were not run.
- Feed registration for Avalonia.Win32 is prepared in D:/Source/Sylinko/nuget-feed;
  registry validation passed. No versions were published.
- On 2026-12-07, the user confirmed Windows interaction checks in the real Everywhere
  worktree, including nonactivating input, IME, focus, shadows, and button interactions.
  The user also visually confirmed that the transparent-to-dark color fade no longer flashes white.
- Rider inspection could not run: the Avalonia repository and consumer worktree are not open in Rider.
- Remaining acceptance: macOS universal Native build and runtime panel checks;
  complete three-package consumer validation and the first real unified CI run.

Logs, temporary configs, and the rendered color fade probe are under
D:/Source/.codex-probes/avalonia-12.2.1. No temporary probe source belongs in commits.

## Native composition probe finding

A real rendering probe passed both WinUI drawing-surface and swapchain paths, including
radius suppression/restoration, resize, compositor callbacks, and unregister/release.
It then reproduced a DirectComposition access violation in SetLeft: copying the SDK
header's float-first overloaded declarations had produced the wrong COM vtable order.
The IDL now uses animation-first slots, matching the existing IDCompositionVisual ABI.
A permanent native clip regression exercises all 12 float setters, visual attach/detach,
and Commit; all four Win32 contract tests pass. The repaired package passed both DirectComposition surface and swapchain checks,
including clip creation, suppression/restoration, and resize. All four native drawing
paths are now exercised; old broken cache copies remain only as clearly named probe
backups and must never be consumed or published. Probe source is NativeSmoke/Program.cs
under the external probe directory and must not be staged.

# Athan Time agent guide

Read the [product requirements](docs/REQUIREMENTS.md) first, then consult the
source and guides relevant to your change. This file owns engineering rules,
the requirements own app behavior, and the specialist guides own procedures
and dated evidence.

## Working rules

- Keep the app simple, offline-first, and compatible with all supported
  Windows, macOS, and Linux targets. Guard OS-specific code and verify managed
  dependencies, native assets, and OS baselines before changing the platform
  matrix. The anonymous GitHub release check is the sole runtime network
  feature. Enable it for new profiles and when a newer app version first opens.
  Preserve a saved opt-out on ordinary restarts and settings imports.
- Prefer direct code and existing helpers. Keep lifecycle, failure, and
  concurrency safeguards. Before removing code or files, check XAML bindings,
  DI, serialization, resource loading, callbacks, and shared build inputs.
- Inspect Git status and diffs before editing and preserve unrelated changes.
  Use scoped searches and read generated outputs or large assets only when
  needed. Preserve required bundled data, media, licenses, provenance,
  migrations, and user data.
- Get explicit user confirmation of the concrete reviewed changes before any
  commit, tag change, push, or GitHub release or asset mutation. Keep published
  versions and binaries unless their exact modification is confirmed. Add
  remotes only on request. Follow the [GitHub readiness guide](docs/GITHUB-READINESS.md)
  for source-only imports and privacy checks. Review both files and proposed
  history for secrets, private paths, author email, internal refs, and large blobs.
- Keep local settings, IDE publish profiles, build outputs, raw generated
  catalogs, caches, diagnostics, and signing secrets out of Git. Keep tracked
  data, media, licenses, and tools visible. Check changed ignore rules with
  `git check-ignore --no-index` on affected paths. Follow `.editorconfig` and
  `.gitattributes` for UTF-8 and line endings.

## C# conventions

Use these patterns for new and modified first-party code and tests. Preserve
serialized names, framework bindings, interface contracts, and existing callers.

| Member | Pattern |
| --- | --- |
| Private field or method | `_lowerCamelCase` |
| Protected field or method | `_PascalCase` |
| Private or protected constant | `_UPPER_CASE` |
| Public constant or exposed fixed value | `UPPER_CASE` |
| Other public member | `PascalCase` |
| Local variable or parameter | `camelCase` |

- Use .NET 11, stable C# 15, and Avalonia. The shared framework and version live
  in `Directory.Build.props`. Keep Avalonia desktop and headless packages aligned.
- Use constructor injection and register desktop services in
  `Program.CreateHost`. Prefer concrete dependencies where sufficient. Use
  interface defaults for behavior derivable from the existing contract. Prefer
  sealed classes and use inheritance, closed hierarchies, or unions where they
  make the model clearer. Check allocations before using value-type union cases
  on frequent paths.
- Prefer meaningful names, focused methods, and comments that explain intent.
  Add concise XML summaries for public types and methods. Use `var` when the type
  is obvious, accurate nullable annotations, `readonly` dependencies, and
  `string.Empty` where a constant expression is unnecessary. Preserve meaningful
  nulls and validate inputs at their boundaries. Use `const` for internal
  compile-time values and `static readonly` for fixed values that need initialization.
- Use ordinal, case-insensitive comparisons for culture-independent identities
  and normalize deserialized string-key dictionaries. Keep linguistic behavior
  explicit.

## App safeguards

- **Prayer times and location.** Use the pinned [Adhan source](ThirdParty/Adhan/README.md)
  and Noda Time's embedded TZDB. Keep UTC event instants consistent across the UI,
  countdown, and reminders. Preserve calculated seconds when applying prayer
  offsets. Calculate daylight from sunrise and sunset before offsets. Treat
  Shoroq as a sunrise marker. Preserve per-location corrections,
  detached summer-time drafts, and first-run city confirmation. See
  [accuracy rules](docs/REQUIREMENTS.md#accuracy-and-summer-time).
- **Persistence.** Prefer JSON for settings and backups. Use the existing owners
  for atomic writes, profile recovery, migration, imports, and cleanup. Preserve
  device-local preferences and reject future-schema downgrades. Use the offline
  SQLite city catalog for bounded searches and the per-user movement database
  for movement data. Keep the tracked compressed catalogs and document data
  regeneration in the [release checklist](docs/RELEASE-CHECKLIST.md#offline-data-updates).
- **Reminders and resource use.** Reuse the shared one-shot timer and app clock.
  Recheck UTC on the dispatcher before delivery. Use change-aware property
  setters, and bounded caches. Keep database work and large allocations off
  ticks. Preserve reminder history, skip missed reminders after clock jumps,
  and keep Test actions independent of the automatic rotation. Stream Ogg
  Vorbis through the existing audio adapter. Keep one Adhkar audio playlist
  across languages, keep filenames unique and preserve per-track switches in
  settings and backups. Ship provenance and license notices for bundled audio.
  Keep custom Adhkar audio in the per-user `AdhkarAudio` folder. Require
  confirmation to delete a copy, and preserve recordings during reset and
  uninstall. Distinguish missing recordings from access failures.
  Reconnect managed recordings copied separately before importing backups
  across devices or operating systems.
  Keep Personalized Adhkar in the
  shared editor, clock, and backup flow. Preserve the independent bundled
  Adhkar and movement reminder languages. Leave custom readings as entered and
  retain stored movement translations. Keep the highlight and
  dismissal deadline on the same reading pace. See [audio and Adhkar](docs/AUDIO.md),
  [movement breaks](docs/MOVEMENT-BREAKS.md), and the
  [reminder lifecycle](docs/REQUIREMENTS.md#reminder-lifecycle).
- **UI and localization.** Use the shared theme and base window. Keep all
  captions in `AthanTime.Net/Data/ui-text.json` with exact key parity across
  English, Arabic, French, Spanish, Turkish, German, Indonesian, and Urdu.
  Preserve RTL for Arabic/Urdu, LTR numeric inputs, and existing selections
  and drafts. Center text vertically in single-line fields and time pickers,
  align coordinate values left, and keep multiline editors top-aligned.
  Use the C# localization extension indexer for code and retain
  the instance indexer and notifications for Avalonia.
  Keep setting help and the offline user guide localized with example values.
  Explain what each settings section does and when its options are useful.
  Refresh affected guide screenshots from a test profile when layouts change.
- **Desktop lifecycle.** Preserve per-user Release single-instance activation
  across sessions, the Debug bypass, tray and macOS Dock restoration, and
  opt-in login startup. Keep login minimization to the first opening and fit
  normal windows to their hosting screen after interactive moves or resizes
  settle. Scope user-data operations to the current OS user and preserve the
  existing profile path and migration behavior. Use the same automatic prayer
  and sunrise reminders, audio, and manual previews in Debug and Release. See
  [desktop requirements](docs/REQUIREMENTS.md#required-behavior)
  and [installation and updates](docs/PACKAGING.md#installation-and-updates).
- **Logging and support.** Use Serilog through `Microsoft.Extensions.Logging`.
  Log once at the handling boundary and keep per-tick activity, raw queries,
  personal text, coordinates, and user paths out of routine logs. Respect
  logging preferences. Support opens a localized draft, and log exports are for
  user review. Keep the approved public contact and official GitHub links in sync.

## Packaging and releases

- Use the shared [deployment policy](docs/PACKAGING.md#deployment-policy).
  Publish self-contained packages with matching runtime and native assets for
  Windows x64, macOS Intel and Apple Silicon, and Linux x64 and ARM64. The
  current macOS baseline is 15. Keep platform, architecture, and package type
  visible in asset names. Preserve prerelease labels and stable installation
  and profile identities.
- For every release, also build a `Portable-Runtime-Not-Included.zip` for
  each supported target. Put `INSTALL-DOTNET-RUNTIME.txt` at its root with
  instructions for that OS and CPU. Verify that the ZIP omits the .NET runtime
  and retains the native libraries and offline data.
- Also ship Windows x64 `Setup-Runtime-Not-Included.exe` for every release.
  Check for the required x64 .NET runtime before installation. Interactive Setup
  opens Microsoft's download guide when it is missing.
- Use `dotnet run tools/Deploy.cs -- build` for repeated release builds and
  follow the [AI deployment guide](docs/AI-DEPLOYMENT.md) for approved GitHub publication.
- Use the shared builder and native recipes. Preserve Unix launcher permissions
  and include [the package guide](packaging/README.txt) at the root of each
  portable ZIP. Keep Windows maintenance
  scoped to the selected installation, use graceful shutdown, and remove only
  owned files. Keep user settings by default. Follow the
  [release checklist](docs/RELEASE-CHECKLIST.md) and
  [Windows signing guide](docs/WINDOWS-SIGNING.md).
- Verify affected payloads, source and checksums before staging or retiring
  generated outputs. Check cleanup targets and links. Write public release
  notes for everyday users with startup steps and essential beta or signing
  caveats. Keep local paths and internal diagnostics out of those notes.

## Change completion rule

Before handing off each change, review affected regression tests, comments,
descriptions, help text, requirements, engineering and agent guidance, and
specialist docs. Check defaults, all translations, build and CI, installers,
licenses, provenance, and generated assets when affected. Update files whose
behavior or instructions changed. Review the final diff and preserve unrelated
work. Refresh affected assets and packages as applicable. Follow [verification](#verification)
and report actual checks, platform limits, and remaining work.

For every change, check whether it affects setting tooltips, translated text,
or the [in-app user guide](docs/USER-GUIDE.md). Update affected tooltips and
examples, keep translation keys in sync across all eight languages, and revise
guide explanations and steps to match the app. Refresh affected screenshots
from a test profile when the displayed UI changes.

## Verification

For app changes, build and test Debug and Release sequentially:

```powershell
dotnet build AthanTime.Net.slnx
dotnet test --solution AthanTime.Net.slnx --no-build
dotnet build AthanTime.Net.slnx -c Release
dotnet test --solution AthanTime.Net.slnx -c Release --no-build
```

- Use existing xUnit v3 fixtures and Avalonia headless tests. Inject clocks,
  fake integrations, and temporary profiles. Cover the changed behavior and
  relevant failures. Check rendered controls, all applicable language/theme
  combinations, DST and clock jumps, and migrations as appropriate. Avoid
  hardware-dependent timing or memory assertions.
- Use isolated fixtures for packaging and matching-OS environments for native
  smoke tests. Run interactive Windows setup or uninstall in Sandbox or a
  disposable desktop account. Record which OS, architecture, and signing paths
  were actually verified. See the
  [native smoke tests](docs/RELEASE-CHECKLIST.md#manual-native-smoke-tests).
- For documentation-only changes, verify links, paths, and consistency.

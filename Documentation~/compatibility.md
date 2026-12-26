# Compatibility and Scripting

## Unity Compatibility

| Module | Availability |
| --- | --- |
| Console | Declared package baseline: Unity `2021.3.0f1` |
| Menu Item | Declared baseline; disabled on Unity 6.0 before `6000.0.43f1` |
| Unity Editor chrome | Declared package baseline; **Quit Automated Editor** needs Unity 7 or newer |
| Package Manager | Unity 6 or newer |
| Project Folders | Unity 7 with the CoreCLR Editor runtime |
| Folder Icons | Declared package baseline; public Project window callback only |

The manifest minimum is not a record of validation against every Unity release.
Several refinements use guarded reflection against Editor internals. When a
required member is absent, the individual refinement remains inactive.

The short window title uses the public callback on Unity 2023.2 and newer.
Earlier supported Editors use the equivalent internal callback through
reflection.

Console stack-trace cleanup is available at the declared baseline. Cleanup runs
when Console entries are rescanned, including newer Editors that store the stack
trace after the message text.

The local-package action follows the Package Manager toolbar refresh and stays
inside its native action row, including the separate toolbar in Unity 7. It
identifies the asset action by its element name, so translated button text does
not prevent the action from appearing.

### Play Mode lifecycle

Domain reload can be disabled, with scene reload either on or off. Editor
preferences, reflection caches, hyperlink registrations, and installed patches
persist across Play sessions. They are Editor-session resources, so the package
does not clear them on each Play entry.

On Unity 6.5 and newer, `OnCodeInitializing` and `OnCodeUnloading` pair service
registration with cleanup. The Console also uses `OnEnteringPlayMode` and
`OnEnteringEditMode` to check its logger lifecycle. If another extension takes
over the log handler, Minimal Editor keeps that ownership intact and continues
filtering through Console rescans.
Older Editors use the corresponding initialization and reload events.
Registration is idempotent, and cleanup removes owned callbacks and Harmony
patches before code unloads.

See Unity's [code lifecycle guidance](https://docs.unity.com/en-us/engine/7000.0/manual/programming-environment/code-reload-serialization/code-reload/code-lifecycle).

On 2026-10-10, all 111 package tests passed in Unity `7000.0.0a8` on macOS,
with no failures or skips. This includes three Play sessions with scene reload
on and three with it off, checking that code does not reload, callbacks and
Harmony postfixes remain registered once, and Editor settings stay intact.
FMOD was not installed, so its optional assembly was not compiled. The older
Editor results below predate these lifecycle changes.

### Verified Editors

On 2026-11-11, after menu move rules replaced the FMOD module, the 66 Menu
Item tests and 11 package contract tests passed in a visible Unity
`7000.0.0a16` Editor on macOS Apple silicon after successful compilation. The
move tests use test commands; FMOD and Steam Audio were not installed, so their
real menus were not exercised. Move rules were not run in Unity 2021.3, 2022.3,
Unity 6, Windows, or Linux. They are skipped with a warning when an Editor
lacks the internal menu calls they need.

The 2026-11-08 performance audit passed all 229 tests in an isolated visible
Unity `7000.0.0a16` Editor on macOS Apple silicon after successful compilation.
The package was embedded and used its bundled Harmony. This includes the new
Console accessor and snapshot regressions and six Play sessions without domain
reload. See the [performance report](performance.md) for measurements, the
earlier fixture failures, and untested versions and integrations.

On 2026-11-08, all 219 Minimal Editor tests passed in Unity `7000.0.0a16`
on macOS Apple silicon, with no failures or skips, after a clean Unity
compilation. The full suite passed in both the shared workspace and an isolated
project. The isolated project contained a copy of this package and used its
bundled Harmony `2.4.2`, without another package supplying Harmony.
Coverage includes Console snapshot invalidation and idle-scan reuse, native
menu removal with different casing, commented and malformed menu definitions,
status-bar ownership, invalid package paths, Project folder filtering, and six
Play sessions without domain reload, with scene reload both enabled and disabled.
The Console notification check allows Unity's asynchronous delivery to complete.
Unity 2021.3, 2022.3, Unity 6, Windows, Linux, and optional FMOD and Assistant
integrations were not rerun for this change. Only `7000.0.0a16` was installed.

On 2026-10-21, the Unity 7 theme audit passed 188 focused tests in
`7000.0.0a11` on macOS Apple silicon after a clean Unity compilation. These
covered Package Manager, Console, menus, Project folder filtering, Editor
preferences and chrome, and repeated Play sessions without domain reload.
The toolbar regression uses Unity's actual toolbar hierarchy and checks
localized action text, placement, repeated refresh, and removal. Older Editors,
Windows, Linux, and the optional FMOD integration were not rerun for this change.

The 2026-10-20 performance and stability audit passed all 231 Minimal Editor
tests in Unity `7000.0.0a11` and all 183 applicable tests in Unity `6000.7.0b2`
on macOS Apple silicon, with no failures or skips. The Unity 6 run used an
isolated project containing copies of the package sources. These runs cover
Console cleanup, menu input recovery and polling, folder filtering, package
resolution with no lockfile, reflection hooks, and repeated Play sessions.
Unity 2021.3 and 2022.3 were not rerun for this audit.

FMOD was not installed. Its optional module compiled in Unity `6000.7.0b2`
against a fixture-only stub assembly and passed four integration checks, plus
96 isolated checks across modern and legacy lifecycle and GUID configurations.
These checks cover the adapter; they do not establish real FMOD integration.

Earlier on 2026-10-20, all 199 Minimal Editor tests passed in Unity `7000.0.0a10` on
macOS Apple silicon, with no failures or skips. This includes the Console
snapshot and logger regressions, canceled-quit handling, menu settings recovery,
package-location checks, status-bar recovery, and repeated Play sessions.
A live Console probe confirmed that search and severity filters restrict the
enumerated rows while total counts remain unchanged; incomplete rescans now
leave those logs intact.

The optional FMOD source passed an isolated harness with 14 checks under each
of the modern and legacy lifecycle configurations. The harness uses Editor
stubs and fake FMOD types. FMOD was not installed in this workspace, so real
integration remains unverified. Older Editors were not rerun for this pass.

EditMode tests passed on macOS Apple silicon on 2026-10-08:

| Editor | Passed | Failed / skipped |
| --- | --- | --- |
| `2021.3.10f1` | 53 | 0 / 0 |
| `2022.3.62f3` | 53 | 0 / 0 |
| `6000.0.68f1` | 101 | 0 / 0 |
| `6000.5.10f1` | 101 | 0 / 0 |
| `6000.7.0b2` | 101 | 0 / 0 |
| `7000.0.0a8` | 101 | 0 / 0 |

The Unity 6+ runs include real Harmony patch registration and the selected
Mono/CoreCLR assembly. Earlier Editors exclude the Package Manager module.
Tests also exercise the actual window-title callback and package asset imports.
These results do not establish coverage for every patch release or host OS.
The recorded runs predate the Project Folders integration.

Both Harmony importers retain serialization version 2 so older Editors can
read their platform settings. Preserve that format and their GUIDs when
changing plugin settings, then validate in both an older Editor and Unity 7.

## Assembly Identities

The package uses these Editor assembly names:

- `MinimalEditor.Console.Editor`
- `MinimalEditor.MenuItem.Editor`
- `MinimalEditor.PackageManager.Editor`
- `MinimalEditor.ProjectFolderVisibility.Editor`
- `MinimalEditor.FolderIcons.Editor`
- `MinimalEditor.Editor`

They are Editor-only and have `autoReferenced` disabled. A consuming Editor
asmdef must explicitly reference the assembly that exposes the API it uses.

## Public API Overview

### Console

`MinimalEditor.Console.Editor.ConsoleLogFilters` provides:

- `SetEnabled(bool)`
- `ClearRules()`
- `AddStringRule(string, bool)`
- `AddRegexRule(string, bool)`

`MinimalEditor.Console.Editor.ConsoleHyperlinks` registers and unregisters handlers
for Console hyperlink `href` values.

### Menu and Editor Chrome

`MinimalEditor.MenuItem.Editor.MenuItemFeatureToggles` controls the menu module,
bundle states, custom definitions, and programmatic path inputs.

`MinimalEditor.Editor.EditorFeatureToggles` controls the options under
**Preferences > Minimal Editor > Unity Editor**:

- `ShortWindowTitle`
- `HideStatusBarExtras` and `HideStatusBarDebugger`
- `HideInspectorHelpButton`, `HideInspectorPresetButton`,
  `HideInspectorAssetLabels`, and `HideAssetPostprocessors`
- `QuitAutomatedEditor`

Menu hiding is controlled only through `MenuItemFeatureToggles`.

Persisted properties write the settings described below. Delegate and manual
path inputs are session-only and need to be registered again after a domain
reload. Update consuming code and assembly references to the current names
when upgrading from an earlier package identity.

## Compile Symbols

| Symbol | Effect |
| --- | --- |
| `MINIMAL_EDITOR_DISABLE_ALL` | Disables every package feature and test asmdef |
| `MINIMAL_EDITOR_DISABLE_CONSOLE` | Disables Console features |
| `MINIMAL_EDITOR_DISABLE_MENU_ITEM` | Disables Menu Item |
| `MINIMAL_EDITOR_DISABLE_PACKAGE_MANAGER` | Disables Unity 6 Package Manager refinements |
| `MINIMAL_EDITOR_DISABLE_PROJECT_FOLDER_VISIBILITY` | Disables Project Folders |
| `MINIMAL_EDITOR_DISABLE_FOLDER_ICONS` | Disables Folder Icons |
| `MINIMAL_EDITOR_DISABLE_UNITY_EDITOR` | Disables every option under **Preferences > Minimal Editor > Unity Editor** |

Module symbols are independent. `MINIMAL_EDITOR_DISABLE_UNITY_EDITOR` leaves
Menu Item available, and `MINIMAL_EDITOR_DISABLE_MENU_ITEM` leaves the title,
status-bar, Inspector, and automated quit options available.

## Persisted Settings

| Area | Storage |
| --- | --- |
| Console | EditorPrefs key `MinimalEditor.Console.HiddenLogFilters` |
| Menu Item | `MinimalEditor/MenuItemSettings.json` in the Unity preferences folder |
| Short title | EditorPrefs key `MinimalEditor.Editor.WindowTitleShortener.Enabled` |
| Status-bar extras | EditorPrefs key `MinimalEditor.Editor.StatusBarExtrasHider.Enabled` |
| Debugger button | EditorPrefs key `MinimalEditor.Editor.StatusBarDebuggerHider.Enabled` |
| Inspector help button | EditorPrefs key `MinimalEditor.Editor.InspectorHelpButtonHider.Enabled` |
| Inspector preset button | EditorPrefs key `MinimalEditor.Editor.InspectorPresetButtonHider.Enabled` |
| Asset labels | EditorPrefs key `MinimalEditor.Editor.InspectorAssetLabelsHider.Enabled` |
| Asset PostProcessors | EditorPrefs key `MinimalEditor.Editor.AssetPostprocessorsHider.Enabled` |
| Automated Editor quit | EditorPrefs key `MinimalEditor.Editor.AutomatedEditorQuit.Enabled` |
| Folder Icons | EditorPrefs keys `MinimalEditor.FolderIcons.Enabled` and `MinimalEditor.FolderIcons.Style` |
| Project Folders | EditorPrefs key `com.martincalander.minimaleditor.projectfoldervisibility.settings.` plus the hash of `Application.dataPath` |

The package rename updates keys, public namespaces, and assembly names while
preserving existing Unity asset GUIDs. Earlier local preferences need to be
configured again under the current keys. The shared Menu Item settings file
keeps its existing location and contents.

Remove the standalone Project Folder Visibility package when upgrading a project
to the integrated module. Keeping both packages would duplicate source GUIDs
and Project window hooks. The integrated test assembly is
`MinimalEditor.ProjectFolderVisibility.Editor.Tests`. Projects that explicitly
list the old package in `testables` should
replace that entry with `com.martincalander.minimaleditor`.

## Third-Party Binary

The Package Manager, Project Folders, and Unity Editor assemblies share
package-owned, Editor-only Harmony builds:

- Editors before Unity 7 use the existing Harmony `2.4.1` Mono build in
  `ThirdParty/MinimalEditor.Harmony.dll`.
- Unity 7 and newer use Harmony `2.4.2` for CoreCLR in
  `ThirdParty/CoreCLR/MinimalEditor.Harmony.dll`.

Complementary importer constraints select one build. The Package Manager module
and its tests remain disabled before Unity 6. Project Folders and its tests
require both Unity 7 or newer and `ENABLE_CORECLR`. No additional Harmony binary
is included for Project Folders. The Package Manager list refresh
supports both the legacy parameterless rebuild and the newer `Rebuild(bool)`
entry point. No shared Harmony UPM dependency is required. See
[Third Party Notices](../Third%20Party%20Notices.md).

After a code reload, Unity 7 can log that an assembly load context was not
unloaded. Harmony 2.4.2 hooks the runtime's JIT compiler the first time it
patches a method and never removes that hook, so its code has to stay loaded.
Do not release it by removing Harmony's `AssemblyResolve` handlers: the next JIT
compilation then calls unloaded code and the Editor crashes.

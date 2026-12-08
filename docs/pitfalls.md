# Pitfalls

Mistakes this repository has already made, kept short so they are not made twice. When something
fails in a way you did not expect, search here for the error text before debugging it.

Add an entry in the same commit as the fix when a bug took longer to find than to fix, came back, or
came from a tool or platform trap. Put new entries at the top, in this shape:

```markdown
## What goes wrong, in a few words

- Symptom: the exact error text, or what you see
- Cause: why it happens
- Fix: what to do about it
- Closed off by: the test, check, or tool that now catches it, or "not yet"
- Seen: date and where (milestone, PR, or commit)
```

A pitfall that could hit another repository is also reported to CodePrint. CodePrint's
`docs/pitfalls/README.md` explains how.

## Agents in a packaged app read an old endpoint.json

- Symptom: an agent reads `%APPDATA%\StartupProfiles\endpoint.json`, gets a port nobody listens on (8791,
  pid 7460, from October), and cannot connect. The app runs fine on 8790, and the real file says so.
- Cause: the Claude desktop app is an MSIX package. Every process it starts (agent shells, `dotnet run`
  dev builds) sees a private copy of `%APPDATA%`: writes go to
  `%LOCALAPPDATA%\Packages\<package>\LocalCache\Roaming\...`, and those files hide the real ones from every
  later process in the package. A dev build run from a Claude session once wrote the copy; the installed
  app, started at login outside the package, keeps writing the real file that agents never see. The same
  happens to data: a dev build started from Claude migrates and edits a private copy, not your data.
- Fix: readers check the pid in the file (alive, a `Loadout` or `StartupProfiles` process, started before
  the file was written) and fall back to the configured port and `/api/health`. The skill does the same
  with `Get-NetTCPConnection`. To see the real files from inside the package, start the reader through
  WMI (`Invoke-CimMethod Win32_Process -MethodName Create`), which runs outside it. Delete the stale
  private copy under `LocalCache\Roaming` once you know nothing in it is needed.
- Closed off by: `EndpointDiscoveryTests` (pid, name and start-time checks), `RunningInstanceTests`.
- Seen: 2026-12-08, Startup Profiles 0.2.0 on the owner's PC, fixed in 0.3.0.

## An empty data folder created too early blocks the data migration

- Symptom: after the rename to Loadout, the app starts with no profiles although `%APPDATA%\StartupProfiles`
  still holds them.
- Cause: `DataMigration` copies the old folder only when `%APPDATA%\Loadout` is missing or empty. Anything
  that puts a file in the new folder first (for example a `config.json` with only the API port) makes
  it look like a finished setup.
- Fix: run `DataMigration` before anything touches the data folder (first line of `Main`), and make
  scripts such as `install.ps1` write to the old folder while the new one does not exist yet.
- Closed off by: `DataMigrationTests` (empty new folder, both folders present, failure half way)
- Seen: 2026-11-23, the Loadout rename

## A WPF layout test passes locally and fails on the CI runner

- Symptom: `Assert.Single() Failure: The collection contained 2 items` in
  `LauncherWindowLayoutTests` on GitHub Actions only.
- Cause: the test showed a real window and expected 7 tiles on one row. The hosted Windows runner has
  a much smaller work area than a dev screen, so the launcher correctly wrapped.
- Fix: derive the expected layout from `SystemParameters.WorkArea` through `LauncherLayout`, never from
  the dev machine's screen size.
- Closed off by: `Seven_profiles_fill_the_rows_the_layout_plans`
- Seen: 2026-10-21, PR #8

## The default ListBox template eats 2 px of the width you give it

- Symptom: a `WrapPanel` in a `ListBox` sized to exactly N tiles shows N-1 per row and orphans a tile.
- Cause: the Aero2 `ListBox` template hardcodes `Padding="1"` on its outer `Border`. It is not a
  `TemplateBinding`, so `Padding="0"` on the `ListBox` does not remove it.
- Fix: put the exact width on the items panel (`WrapPanel`), not on the `ListBox`.
- Closed off by: `LauncherWindowLayoutTests`, which measures the real window
- Seen: 2026-10-21, PR #8 review

## WPF UI reshapes the toggle inside the app's combo box

- Symptom: after adopting DotNetLib.Tray, every combo box shows bare text with its chevron on the left
  and no border.
- Cause: `TrayResources.Merge` brings WPF UI's implicit control styles. The app's `ComboBox` template in
  `Themes/Controls.xaml` hosts a plain `ToggleButton`, which picked up WPF UI's `ToggleButton` style and
  was left-aligned and shrunk. The app's own implicit styles only cover the controls they name.
- Fix: `Style="{x:Null}"` on the inner `ToggleButton`. Check any other template part that is a bare
  standard control.
- Closed off by: not yet (offscreen renders); reported to CodePrint as a #pitfall
- Seen: 2026-10-02, DotNetLib adoption

## The themed combo box ignores DisplayMemberPath

- Symptom: a combo box bound to records shows `Choice { Value = Default, Label = Ask me }` as the
  selected text, while the open list looks fine.
- Cause: the `ComboBox` template in `Themes/Controls.xaml` shows the selection through a plain
  `ContentPresenter` on `SelectionBoxItem`, which falls back to `ToString()` and skips
  `DisplayMemberPath`.
- Fix: give option records a `ToString()` that returns the label (`Config/Choice`,
  `Discovery/PlacementOption`), or bind the template's presenter to `SelectionBoxItemTemplate`.
- Closed off by: not yet (checked by offscreen renders only)
- Seen: 2026-10-02, profile editor redesign (commit d1a4cc5)

## Emoji buttons draw black on the dark theme

- Symptom: the icon picker's emoji are almost invisible in dark mode.
- Cause: WPF draws emoji in one color (no color font support). A button style without a
  `Foreground` setter gives them the default black.
- Fix: set `Foreground` to `App.Text` in any style that shows emoji (`App.EmojiButton`), and check
  dark mode in a render.
- Closed off by: not yet
- Seen: 2026-10-02, icon picker (commit d1a4cc5)

## A packaged app's shell sees a different AppData and HKCU

- Symptom: `install/install.ps1` reports success, but the app is not in
  `%LOCALAPPDATA%\Programs\Loadout` (before the rename: `...\StartupProfiles`), nothing starts at
  login, and the data files read from `%APPDATA%\Loadout` are old or missing compared with what the running app shows.
- Cause: a process started inside a packaged (MSIX) app, such as the Claude desktop app and every
  shell or agent it starts, has AppData and some HKCU writes redirected into a private copy under
  `%LOCALAPPDATA%\Packages\<package family>\LocalCache\...`. The install lands there, and reads see
  that copy instead of the real data folder.
- Fix: run `install.ps1`, `uninstall.ps1`, and anything that reads or writes the app's data or HKCU
  from a normal terminal, or start it through `explorer.exe` to leave the package context. Read live
  data through the loopback API (`GET /api/...`, see [API.md](API.md)), which is not redirected.
  [HANDOFF.md](../HANDOFF.md) (Build, test, run) has the same note.
- Closed off by: not yet
- Seen: 2026-09-18, commit 5a88af7 (documented in HANDOFF.md)

## Two resources with one key crash the app on startup

- Symptom: `InvalidOperationException` with `'System.Windows.Style' is not a valid value for
  property 'Background'` as soon as any `ScrollBar` renders. The installed app died during the first
  launcher `Show`. Before the cause was found it looked like a crash on resize.
- Cause: the scrollbar `Thumb` style and the scroll thumb color token both used the key
  `App.ScrollThumb`. `Themes/Controls.xaml` is merged after the theme token dictionaries, so the style
  shadowed the brush, and `Background="{DynamicResource App.ScrollThumb}"` resolved to a `Style`.
- Fix: give styles and brushes distinct keys. The thumb style is now `App.ScrollThumbStyle`. The
  global dispatcher exception handler writes such crashes to `error.log`, which is how this was found.
- Closed off by: not yet (no test checks for duplicate resource keys across merged dictionaries)
- Seen: 2026-09-01, commit 5bdc5df (after commit 33b9c46 fixed the wrong suspect, the horizontal
  scrollbar track orientation)

## The WPF markup compile asks for a runtime that is not installed

- Symptom: building `Loadout.App` fails in the WPF markup-compile step because it asks for
  the shared runtime `10.0.9`, while the dev box only has `10.0.7` installed. The exact message was
  not recorded.
- Cause: the SDK resolves a newer patch runtime for the WPF markup-compile helper than the one
  installed on the machine.
- Fix: `src/Loadout.App/Loadout.App.csproj` pins
  `<RuntimeFrameworkVersion>10.0.7</RuntimeFrameworkVersion>`. Roll-forward still runs the app on
  newer patches. Remove the pin once the machine has a matching runtime. See
  [ADR 0001](adr/0001-local-wpf-mvvm.md).
- Closed off by: not yet
- Seen: 2026-08-31, commit 7cda859

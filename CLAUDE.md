# KUDUPACK

A lightweight archive tool for Windows: open, extract and create ZIP, 7Z, RAR, TAR.GZ and more, and make ISO disc images.
Part of the KUDU family of free, open-source Windows apps by Azeem Bukhari.

## Working with Azeem (the owner)

- **Branches:** work on `main` and push to `main`. Ask before creating any other branch.
- **New features:** first say what you understood, and ask your doubts and suggestions, one question at a time.
  Only start building when Azeem says "build".
- **Look:** keep the app's current look. No redesigns unless asked.
- **About window credit:** "Made by Azeem, with Claude and ♥" (the heart in the accent colour). Keep it.
- **Commits:** author `Azeem Bukhari <12558389+azeembukhariprivate@users.noreply.github.com>`. Clear messages that say
  what changed and why. Don't put AI model names or versions in commits, code or docs.
- **Words:** the app's text, README and release notes use plain everyday words, not technical jargon.
- **Before pushing:** build and run the tests locally, and re-read the diff. After pushing, watch the GitHub Actions
  build until it's green; fix failures, never skip or disable a test to get green.

## How the app is built

- .NET Framework 4.8 WPF app (XAML views in `src/KUDUPACK/Views`, themes in `Themes/`). It builds on Windows (elsewhere
  with `-p:EnableWindowsTargeting=true`).
- Archive work is done by the bundled 7-Zip; its licences are in `licenses/` and THIRD-PARTY-NOTICES.txt. Keep those
  up to date when changing the 7-Zip version.
- It doesn't use kudu-common (it came first), and has no `--self-test`.
- Extracting must never write outside the chosen folder (blocked "zip-slip" names like `..\..\evil.exe`) and must ask
  before replacing files already there. `tests/KUDUPACK.Tests` checks this with real harmful archives on Windows.
- Other languages (1.1): `Core/Lang.cs` and `LangCommon.cs` are copies of kudu-common's (change both when one changes);
  `Views/LangUi.cs` is KUDUPACK's own version of kudu-common's LangUi (the choice is kept as `AppLanguage` in the
  registry, or next to a portable copy; Settings shows it as chips like the theme). Each window is put into the chosen language as it's shown;
  messages, file-dialog titles and texts built in code call `Lang.T` on whole sentences. The Explorer menu words stay in
  English. Texts are in `src/KUDUPACK/Lang/<code>.txt`, listed and checked with kudu-common's
  `tools/lang.py list|check ../kudupack` (texts only in XAML are added by hand); when adding or changing a text, add it
  to every language file.

- Find in archives (1.3): `Core/ArchiveSearch.cs` (`Matches`: a part of the name or a * ? pattern, several with ";";
  `ArchivesIn`: files that look like archives, the first part only of split ones, subfolders when asked, never through
  links; `Search`: each one opened with `ArchiveSession.Open`, nobody asked for passwords, unreadable ones skipped and
  named). `Views/FindWindow.xaml`; a double-click opens the archive at the file's folder (`MainWindow.ShowFind`).

- Repair damaged ZIPs (1.4): `Core/ZipRepair.cs` (`Repair`: the ZIP's own list of files when it's there (ZIP64 too, and
  data put before the ZIP), else each file's own header found by its mark; sizes after the data (`FindDescriptor`);
  stored and Deflate files unpacked and checked by CRC-32 and size, password-locked and other packings kept unchecked;
  the later copy of a name wins; packed data copied as it is into "name (repaired).zip" (`OutputPath`), written as
  ".unfinished" first; the damaged file is only read). `MainWindow.RepairZip`: the start page's "Repair a ZIP…", and
  offered when a ZIP won't open (`OpenArchiveAsync`) or its test finds errors (`Test_Click`).

- Archives inside archives (1.5): `ArchiveSession.OpenInside` takes the file out into a temporary folder (removed in
  `Dispose`) and opens it with `InsideOf` set (`ShownName` "a.zip › b.zip"; `CanModify` false). `MainWindow`: a
  double-click on a name that looks like an archive (`ArchiveEngine.LooksLikeArchiveName`) calls `OpenInsideAsync`; the
  archives it came from wait in `_outer` with their folder; "Back to …" / Backspace at the top (`BackOut`); extracting
  goes beside the outermost one (`OutsideFolder`); not put in Recent, not repaired or moved to the Recycle Bin.

- Portable mode (1.6): `Core/Portable.cs` is a copy of kudu-common's (change both when one changes). The portable zip
  carries `KUDUPACK.portable` (put in by the workflow); with it next to the exe, `Settings` keep everything in
  `Data\settings.txt` (`SettingsStore`) instead of `HKEY_CURRENT_USER\Software\KUDUPACK`. `Portable.Start()` (first
  in `App.OnStartup`) brings this PC's settings the first time; KUDUPACK keeps no other files (`AppInfo.PortableLeaveOut`
  is empty). The Explorer menu and file types still go into the registry. `TestPortable`, and on Windows
  `TestWindowsPortableBringsSettings` (a test key of its own, removed afterwards).

- Commands for scripts (1.7): `Core/Commands.cs` (`--list` (`--csv`), `--extract` (`--to`; else `Paths.UniqueFolder` beside
  each; `--existing` keep-both (the usual)/skip/replace through `ProgressReporter`'s question), `--test`, `--create`
  (`FormatOf` the ending, `--level`; never replaces a file, never inside what's packed), `--find` (`ArchiveSearch`, `--in`,
  `--subfolders`), `--repair` (`ZipRepair`); exit 0 done, 1 empty/left out/damaged/none found/lost, 2 wrong command
  line, 3 couldn't). Nobody is asked anything: password-protected archives are refused (no password on a command line).
  `Core/Scripting.cs` and `cli/` are copies of kudu-common's (change both when one changes). `Program.Main`
  (`StartupObject`) runs the commands before the app starts; `cli/` is built in the workflow as `KUDUPACK.com` and tried
  from PowerShell and a batch file. Output stays in English. `CommandTests.cs` (`TestWindowsCommands` on Windows).

- Locked files and more kinds (1.8): `Core/LockedFiles.cs` (`KindOf`: .gpg/.pgp/.asc OpenPGP, .age age; `NameBefore`/`SafeName`:
  the name inside never climbs out; `ToolRun`: the file goes through the program's input and output, so no file name or
  password is on its command line). `Core/Gpg.cs`: GnuPG installed on the PC first (registry `Software\GnuPG`), else
  `gnupg\bin` next to the exe (the usual key list, also when portable; its agent is stopped when KUDUPACK closes, and by
  the installer); passwords only in GnuPG's own window; `Decrypt` into `Paths.NewTempFolder("unlocked")`, the signature
  read from the status lines (`SignatureCheck`, check only); `Encrypt` for chosen keys or a password; `Keys`, `Import`.
  `Core/AgeTool.cs`: `age\age.exe` (64-bit); a password through age-plugin-batchpass and AGE_PASSPHRASE for that run;
  key files remembered as a path (`Settings.AgeKeyFile`). `ArchiveSession.Open` refuses locked files (so commands do);
  `MainWindow.OpenLockedAsync` unlocks, then `ArchiveSession.OpenUnlocked` (like an archive inside another;
  `OutsidePath` is the locked file) or offers to save a single file. `CompressWindow`: "Lock it for sharing" makes the
  archive in a temporary folder, then locks it into place. Explorer: "Open with" for the locked kinds, the default only
  when no other program has the kind (never .asc). `Core/MoreFormats.cs`: kinds 7-Zip reads that SevenZipSharp doesn't name
  (zstd, VHDX, VMDK, QCOW, ext), added by 7-Zip's own numbers and found by their first bytes; disc images (.iso, .img,
  .udf) are named UDF when they have it, else ISO, as the library takes images with both for TAR. `tools/get-helpers.ps1`
  fetches GnuPG and age (pinned SHA-256) into `helpers\` (not in git), and with `-SourceTo` GnuPG's source, which the
  workflow publishes beside each release (GPL). `LockedTests.cs` runs real gpg and age.

- ISO disc images (1.9): `Core/IsoMaker.cs` (Windows' own IMAPI2 through late-bound calls, so nothing extra is shipped;
  ISO 9660 + Joliet + UDF, data only, never bootable; `NeedsUdfOnly`: a file over 4 GB, folders deeper than 7 or a name
  over 64 characters, and any refusal from Windows' maker, make it again in UDF only (`CreateOptions.UdfOnly`, told to
  the person); `DiscName`: A-Z a-z 0-9 _ . only, 15 at most; written as "name.iso.unfinished" first). `CreateFormat.Iso`
  in `ArchiveCreator` (no level, password or parts; "Lock it for sharing" still works). `CompressWindow`: the ISO chip and
  the "Disc name" box, filled from the archive name until typed. `--create x.iso [--disc-name]`. `IsoTests.cs`; the
  workflow also mounts one made by the app and reads its name and a file.

```
./tools/get-helpers.ps1        (GnuPG and age into helpers\, once; needs 7-Zip)
dotnet run --project tests/KUDUPACK.Tests -c Release
dotnet build src/KUDUPACK/KUDUPACK.csproj -c Release -o out/KUDUPACK
```

## Releasing

1. Raise `<Version>` in `src/KUDUPACK/KUDUPACK.csproj`.
2. Commit and push to `main`.
3. GitHub Actions (`.github/workflows/build.yml`, Windows) tests and builds the app. When no release exists yet for that
   version it creates the `v` tag and publishes the installer and portable zip on the Releases page, plus a copy named
   `KUDUPACK-setup.exe` that the README's download button links to (`releases/latest/download/KUDUPACK-setup.exe`).
   Pushes that keep the same version only build.

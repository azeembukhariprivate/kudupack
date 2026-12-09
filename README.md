<p align="center">
  <img src="docs/logo-512.png" alt="KUDUPACK logo" width="128">
</p>

<h1 align="center">KUDUPACK</h1>

<p align="center">A lightweight archive tool for Windows. Open, extract and create ZIP, 7Z, RAR, TAR.GZ and more.</p>

<p align="center">
  <a href="https://github.com/azeembukhariprivate/kudupack/releases/latest/download/KUDUPACK-setup.exe"><img src="https://img.shields.io/badge/Download-KUDUPACK%20for%20Windows-2ea44f?style=for-the-badge" alt="Download KUDUPACK for Windows"></a>
  <br>
  <sub>The installer for Windows 10 and 11, always the latest version · <a href="https://github.com/azeembukhariprivate/kudupack/releases/latest">portable zip and what's new</a></sub>
</p>

---

## Features

- **Open and extract** ZIP, 7Z, RAR, TAR, GZ, TGZ, BZ2, XZ, ZST (and `.tar.zst`), ISO, CAB, ARJ, LZH, WIM, CPIO, DEB, RPM and split archives (`.001`, `.part1.rar`).
- **Look inside more kinds of file**: Windows installers (`.msi`, `.msix`, `.appx`), Windows setup images (`.esd`, `.swm`), virtual machine disks (`.vhdx`, `.vmdk`, `.qcow2`), disk images (`.img`), Mac packages (`.pkg`, `.xar`), NuGet packages, Windows help files (`.chm`), SquashFS and `.zipx`.
- **Locked files (OpenPGP and age)**: open `.gpg`, `.pgp`, `.asc` and `.age` files. KUDUPACK unlocks them into a temporary folder that is emptied when you close them. A locked archive then opens like any other; a locked single file can be saved. OpenPGP passwords are typed only in GnuPG's own window, and when a file is signed, KUDUPACK says whether the signature matches. When making an archive, *Lock it for sharing* locks it for the people you choose (from your GnuPG keys, or age public keys you paste) or with a password. KUDUPACK uses GnuPG when it's already on your PC (Gpg4win, Kleopatra), with the same keys, and brings its own copy of GnuPG and age otherwise.
- **Create** ZIP, 7Z, TAR, TAR.GZ, TAR.BZ2 and TAR.XZ archives, with five compression levels.
- **Make ISO disc images** from files and folders, with a disc name of your choice, made by Windows' own disc image maker. They open in Windows, Mac and Linux, mount as a drive with a double-click, and work in virtual machines and for burning to a disc (data discs only; they can't start a PC). A file of 4 GB or bigger goes in too: the image is then made in the newer disc format (UDF) only, and KUDUPACK tells you that very old systems, some TVs and car stereos may not read it.
- **Passwords**: AES-256 for ZIP and 7Z, with the option to hide file names in 7Z.
- **Split archives** into 100 MB, 700 MB or 4 GB parts.
- **Browse before extracting**: folder tree, search, sorting, and quick preview of images and text files.
- **Archives inside archives**: double-click a ZIP, 7Z, RAR or other archive that's inside the one you're looking at and it opens right there, in one step. *Back to …* (or Backspace) goes back out; extracting from it puts the files next to the archive you first opened.
- **Drag files out** of an archive straight into any folder, or drop files in to add them (ZIP and 7Z).
- **Extract many archives at once**, each into its own folder.
- **Find in archives**: which archive holds a file? Choose a folder, type part of a name or a pattern like `*.pdf`, and KUDUPACK looks inside every archive there (and in its subfolders) without extracting anything. Double-click a file found to open its archive at that spot.
- **Repair damaged ZIP files**: a ZIP that won't open, or a download that stopped part-way, can still hold whole files. *Repair a ZIP…* checks every file in it and saves each one that's still whole into a new ZIP beside it, `name (repaired).zip`, and tells you which files couldn't be saved and why. The damaged file is never changed. KUDUPACK also offers this when a ZIP won't open or its test finds errors.
- **File Explorer integration**: *Extract here*, *Extract to folder* and *Add to archive* in the right-click menu, and double-click to open archives. Locked files get KUDUPACK in *Open with*, without taking them away from another program (like Kleopatra) that already opens them.
- **Safe extraction**: files never land outside the folder you chose, even from archives with names like `..\..\Startup\evil.exe` made to trick extractors; KUDUPACK leaves those out and tells you.
- **Keeps Windows' download warning**: files extracted from an archive you downloaded keep the "downloaded from the internet" mark, so Windows SmartScreen and Office's Protected View still warn before opening them, as with File Explorer.
- **Never overwrites silently**: when files with the same names are already there, choose to replace them, keep both (the new copy gets a number, like `report (2).pdf`) or skip them.
- **Optional clean-up**: move the archive to the Recycle Bin after a successful extract.
- **Commands for scripts**: list, extract, test, create, find in and repair archives from a console or a batch file, without a window (see *Command line* below).
- **Light and dark mode**, following your Windows setting.
- **In your language:** English, Malayalam (മലയാളം), Hindi (हिन्दी), Tamil (தமிழ்), Spanish, French, German and Arabic (with the windows mirrored for right-to-left). KUDUPACK starts in the same language as Windows when it has it; choose another in Settings.
- **Update check** against this repository's releases. Nothing is downloaded without asking.

RAR archives can be opened and extracted, but not created.

## Download

**[Download the installer](https://github.com/azeembukhariprivate/kudupack/releases/latest/download/KUDUPACK-setup.exe)** (`KUDUPACK-setup.exe`, always the latest version), or get any of these from the [Releases page](https://github.com/azeembukhariprivate/kudupack/releases/latest):

- `KUDUPACK-x.y.z-setup.exe`: installs for your user account, adds a Start menu entry, and can add the right-click menu.
- `KUDUPACK-x.y.z-portable.zip`: unzip anywhere (a USB stick, say) and run `KUDUPACK.exe`. Nothing is installed: it keeps its settings in a `Data` folder next to it, and the first time it brings along the settings KUDUPACK already has on that PC. (Delete `KUDUPACK.portable` to have it use Windows' usual place instead. The right-click menu and opening archives with a double-click, when switched on, still go into Windows.)

Requires Windows 10 or 11. The .NET Framework 4.8 it uses is already part of Windows.

Windows SmartScreen may warn about a new app from an unknown publisher. Choose **More info → Run anyway**.

## No administrator rights needed

KUDUPACK runs as a normal user. The installer, settings, right-click menu and file associations are all stored for your Windows account only.

If you need to extract into a protected location such as `C:\Program Files`, KUDUPACK will tell you. Close it and start it with **Run as administrator** for that one task.

## Command line

```
KUDUPACK.exe "archive.zip"                    open an archive
KUDUPACK.exe --extract-here "archive.zip"     extract next to the archive
KUDUPACK.exe --extract-folder "archive.zip"   extract into a new folder named after the archive
KUDUPACK.exe --add "file or folder"           open the Create archive window
```

### Commands for scripts

Typed in a console or a batch file as `kudupack` (from KUDUPACK's folder), these run without a window, wait until
they're done, write plain lines a script can read and end with an exit code: 0 done, 1 done and something was found
(an empty archive, files left out, damage, nothing found, files lost), 2 the command line was wrong, 3 it couldn't be
done.

```
kudupack --list "archive.7z" [--csv]
kudupack --extract "a.zip" "b.rar" [--to "folder"] [--existing keep-both|skip|replace]
kudupack --test "a.zip" "b.7z"
kudupack --create "new.zip" "file" "folder" [--level 0-4]
kudupack --create "backup.iso" "folder" [--disc-name "Backup"]
kudupack --find "*.pdf" --in "folder" [--subfolders] [--csv]
kudupack --repair "damaged.zip" [--to "new.zip"]
kudupack --help
```

Without `--to`, each archive goes into a new folder named after it, beside it. Files already there are never replaced
unless you say `--existing replace`: the usual is to keep them and give the new ones a number. Names that would land
outside the folder are never written, as in the window. `--create` never replaces a file, and takes its kind from the
new name's ending (.zip, .7z, .tar, .tar.gz, .tar.bz2, .tar.xz, or .iso for a disc image). Password-protected archives, and files locked with
OpenPGP or age (.gpg, .age), are left to the window: passwords and keys aren't taken on a command line, where other
programs could see them.

## Build from source

You need Windows with the [.NET SDK](https://dotnet.microsoft.com/download) (8 or later) and [7-Zip](https://www.7-zip.org)
installed. `tools/get-helpers.ps1` fetches GnuPG and age (each checked against its known SHA-256) into `helpers\`, which
the build puts next to KUDUPACK.exe.

```
git clone https://github.com/azeembukhariprivate/kudupack.git
cd kudupack
./tools/get-helpers.ps1
dotnet run --project tests/KUDUPACK.Tests
dotnet build src/KUDUPACK/KUDUPACK.csproj -c Release -o out/KUDUPACK
```

The tests check that extracting never writes outside the chosen folder (archives with names like `..\..\evil.exe` or `\Windows\…`) and that files already there are replaced, kept or skipped as chosen. They also lock and unlock real files with GnuPG and age (keys, passwords, wrong passwords, signatures, changed files). They build real harmful ZIP files and extract them, which needs Windows; on other systems only the name checks run.

The app is in `out/KUDUPACK`. To build the installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php) and compile `installer/KUDUPACK.iss`.

## Publishing a new version

1. Change `<Version>` in `src/KUDUPACK/KUDUPACK.csproj`.
2. Commit and push to `main`.
3. GitHub Actions tests and builds the app. When no release exists yet for that version, it creates the `v` tag and publishes the installer and portable zip on the Releases page. Pushes that keep the same version only build.

## License

KUDUPACK is released under the [MIT License](LICENSE).

It uses the 7-Zip engine (GNU LGPL, with the unRAR restriction) and SevenZipSharp (GNU LGPL 3.0), and brings GnuPG (GNU GPL 3; its source code is published beside each release) and age (BSD 3-clause). See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The names and logos aren't part of the licence: a changed copy needs a name and logo of its own. See [TRADEMARKS.md](TRADEMARKS.md).

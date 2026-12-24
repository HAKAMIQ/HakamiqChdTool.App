# CHD Tool

[![Latest release](https://img.shields.io/github/v/release/HAKAMIQ/HakamiqChdTool.App?label=release)](https://github.com/HAKAMIQ/HakamiqChdTool.App/releases/latest)
[![CI](https://github.com/HAKAMIQ/HakamiqChdTool.App/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/HAKAMIQ/HakamiqChdTool.App/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4)

A Windows desktop app that converts disc images to CHD, verifies CHD files and
extracts them back, without typing `chdman` commands. The interface is
available in Arabic and English, with light and dark themes.

![CHD Tool main window](docs/hakamiq-chd-tool.png)

## Features

- **Convert to CHD** from ISO, CUE/BIN, GDI, TOC, CloneCD, Alcohol 120% (MDS/MDF),
  ECM, CSO, ZSO and raw
  hard-disk images, or from a ZIP, 7Z or RAR that holds one disc image.
- **Verify** existing CHD files, with optional Redump DAT matching that you
  provide.
- **Extract** CHD back to CUE/BIN (CD), GDI (Dreamcast GD-ROM), ISO (DVD) or IMG (hard disk).
- **History** of finished operations on your computer, with CSV and JSON reports.
- **Batch queue** with progress, cancel and retry for single files or whole
  folders.
- **Checks before work starts**: unreadable files, unsafe CUE paths, missing
  tracks, unsupported layouts and invalid output paths stop the job before any
  tool runs.
- **Explorer right-click menu** (optional): Convert to CHD, Extract and Verify
  straight from File Explorer.
- **Library organizer** (optional): plans moves from DAT matches, never deletes
  files, and keeps a journal so every move can be undone.

## Download

**Latest: v3.0.0.** If you are not sure which file to pick, download the first one.

| File | When to use it |
| --- | --- |
| [`HakamiqChdTool-v3.0.0-win-x64-self-contained.zip`](https://github.com/HAKAMIQ/HakamiqChdTool.App/releases/download/v3.0.0/HakamiqChdTool-v3.0.0-win-x64-self-contained.zip) | **Recommended.** Includes the .NET 10 runtime; nothing else to install. |
| [`HakamiqChdTool-v3.0.0-win-x64-runtime-required.zip`](https://github.com/HAKAMIQ/HakamiqChdTool.App/releases/download/v3.0.0/HakamiqChdTool-v3.0.0-win-x64-runtime-required.zip) | Smaller. Needs the [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0). |

The release page also lists `igir-5.8.1-source.tar.gz`, the GPL-3.0 source of
the bundled igir; you do not need it to use the app. GitHub shows the SHA-256
of each file next to it. All versions are on the
[Releases page](https://github.com/HAKAMIQ/HakamiqChdTool.App/releases).

### What's new in v3.0.0

Changes since v2.0.1:

- The original is deleted after conversion only when all its data was read back
  from the new CHD; otherwise it is kept and the row says why. Off by default.
- New History window with every finished operation, kept only on your computer, and
  CSV or JSON reports with or without folder paths.
- After an unexpected close, the next start offers to add the files that did not
  finish.
- Folders with paths longer than 260 characters work.
- Esc closes the tool windows when nothing is running in them.
- Recompress CHD files works when you save into the folder of the original: the
  new file is named `Game (Recompressed).chd` and nothing is overwritten.
- The Recompress window shows progress, sizes, space saved, time, the integrity
  check and the new file for each game, and can keep copies that save under 1%.
- The CHD verification result: you can now select and copy the file name and the
  report values with the mouse or the keyboard.
- The sections of the verification result and About windows now have names for
  screen readers.
- Screen readers now read the option rows and the links in About by their names;
  they used to hear internal names.
- Windows High Contrast: the app now uses the colours of the contrast theme, and
  follows it when you switch it on or off while the app is open.
- Portable mode: conversion logs are now kept in the `.portable` folder with the
  other logs, as Options says.
- If replacing an existing output fails and the old file cannot be put back, the
  log now says where the old file is kept.
- CUE, GDI, TOC, NRG and CD ISO files convert when the file or its folder has an
  Arabic, Japanese or accented name; chdman used to answer "No such file".
  Archives with such names inside convert too.
- TOC files: a track without a written length no longer leaves the conversion
  running forever, and a second data track is no longer stored empty.
- If the app closes unexpectedly, the tools it started stop with it instead of
  running on in the background.
- Large batches finish without freezing the window, and small files convert
  faster.
- After a crash, the next start offers to clean the unfinished files left beside
  the output folder.
- A settings file that cannot be read is kept as `config.json.unreadable` before
  new settings are saved.
- The app has its own colours: a crimson name and logo, and a deep teal for
  buttons and selections instead of the default Windows blue. They were derived so
  that every contrast ratio stays exactly what it was.
- Explanations are asked for, not forced: where an option needs one, a small
  circled "!" sits beside it. Click it to open, Esc or a click outside to close.
  Fourteen explanations that appeared whenever the pointer passed over them are
  gone, and the option texts are written in plainer words.
- The CHD verification result window fits its content: no scrollbar, and the
  "What to do next" line is no longer cut off.

### What's new in v2.0.1

A fix release for v2.0.0:

- In the quick window, a file you stop is no longer started again.
- Watch folder: a CUE, GDI or TOC sheet waits until every track file it names
  is fully copied, and a track file named by a sheet that is already in the
  folder is converted only through that sheet, not again on its own.
- Watch folder: after you turn watching off or choose another folder, files
  from the old folder are no longer added, and the new folder keeps being
  watched.

### What's new in v2.0.0

- Xbox section: converts Xbox games to XISO and Xbox 360 games to Games on
  Demand or ZAR, checked against the source before they are kept.
- Recompress CHD files: makes existing CHDs smaller and verified, beside the
  original or in another folder, kept only when they save at least 1% unless you
  choose otherwise.
- Optional Explorer right-click menu with a small quick window, a watch folder,
  and command-line options for scripts (`--start`, `--exit-when-done`).
- A result bar after each run with counts, space saved and time, and "When
  done" to sleep or shut down after the run.
- Target emulator setting (PCSX2/PPSSPP or RetroArch), a rebuilt Options window
  with search, and plain Arabic wording across the app.
- Dreamcast GD-ROM CUE files convert with their tracks in place, and PSP CSO
  files get the same hunks as PSP ISO files.

Full list: [changelog](docs/release-notes/CHANGELOG.md).

## Quick start

1. Extract the ZIP to a normal local folder, such as `C:\Tools\HakamiqChdTool`.
2. Run `HakamiqChdTool.exe`.
3. Choose **Convert to CHD**, **Extract from CHD** or **Verify CHD**.
4. Add files or a folder, or drag them onto the queue.
5. Pick an output folder and select **Start processing**.

Try one disc first so you can check the result before a large batch.

## Supported inputs

| Input | Convert | Notes |
| --- | :---: | --- |
| ISO | Yes | Converted as a DVD-type CHD; PS2 and PSP discs are recognized. |
| CUE/BIN | Yes | Add the `.cue`; every referenced `.bin` must be in the same folder. |
| GDI, TOC | Yes | Keep the descriptor and all track files together. |
| CloneCD (`.ccd`) | Yes | Converted through a temporary CUE; `.sub` subchannel data is not kept. Also inside archives. |
| Alcohol 120% (`.mds`) | Yes | CD or DVD; add the `.mds`. Subchannel data is not kept. Also inside archives. |
| ECM (`.bin.ecm`, `.img.ecm`) | Yes | Decoded and checked first; keep the `.cue` next to it. Also inside archives. |
| CSO | Yes | Expanded to a temporary ISO first; the source is not changed. |
| ZSO | Yes | Needs the `ZISO` signature; also inside ZIP, 7Z and RAR. |
| Hard-disk image (`.img`, `.hdd`) | Yes | Only with the *Hard disk image* profile selected in Settings. |
| ZIP, 7Z, RAR | Yes | Must contain one supported disc image. |
| CHD | Verify / Extract | Not converted again. |
| NRG | Limited | Only where the workflow can handle it safely. |
| CDI | No | Rejected with a message. |
| PS3 | Detect only | Experimental; for information and verification. |

Full details: [Supported formats](docs/FORMATS.md).

## Requirements and limits

- Windows 10 (version 1809 or later) or Windows 11, x64.
- The bundled MAME `chdman` 0.289 needs a processor with x86-64-v2 support.
- Not every disc layout can be converted; the app tells you why before it
  starts.

## Bundled tools

| Tool | Version | Used for |
| --- | --- | --- |
| MAME `chdman` | 0.289 | Creating, verifying and extracting CHD |
| 7-Zip | 26.06 | Reading ZIP, 7Z and RAR |
| CsoKit | 0.6.6 | Expanding CSO and ZSO |
| igir (optional) | 5.8.1 | Read-only DAT reports for the library organizer |
| xdvdfs | 0.8.3 | Xbox games to XISO; unpacking Xbox 360 games |
| iso2god-rs | 1.8.1 | Xbox 360 games to Games on Demand |
| ZArchive | 0.1.2 | Xbox 360 games to ZAR |

Every bundled tool is pinned by SHA-256 and checked before use. Versions and
sources: [Tools/VERSIONS.md](Tools/VERSIONS.md).

## Documentation

- [User guide](docs/USER_GUIDE.md)
- [Supported formats](docs/FORMATS.md)
- [Conversion options](docs/CONV_OPTS.md)
- [Errors and logs](docs/ERRORS.md)
- [Changelog](docs/release-notes/CHANGELOG.md)
- [All documentation](docs/README.md)

## Security

Dependencies are locked and bundled tool hashes are pinned. The CycloneDX SBOM
is in [docs/sbom.cdx.json](docs/sbom.cdx.json). GitHub shows the SHA-256 of
every release file, and packages built by the release workflow also have GitHub
build provenance attestations. To report a vulnerability, see
[SECURITY.md](SECURITY.md).

## Legal

CHD Tool does not include games, ROMs, BIOS files, disc images, Redump
databases, keys or firmware. Use it only with files you own or are allowed to
process. See the [legal notice](docs/legal/LEGAL.md) and
[third-party notices](docs/legal/3P_NOTICE.txt).

## Building from source

Requires the .NET SDK pinned in [`global.json`](global.json).

```powershell
dotnet restore .\HakamiqChdTool.App.csproj --locked-mode
dotnet build .\HakamiqChdTool.App.csproj -c Release --no-restore
```

Tests and local checks are described in [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)

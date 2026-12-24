# User guide

This guide covers the normal local workflow for CHD Tool. For format-specific details, see [Supported formats](FORMATS.md).

## Before you start

Extract the release ZIP to a normal local folder before running the app. Do not run it from inside the ZIP, from a repository `bin` or `obj` folder, or from a protected Windows folder.

A short writable path such as `C:\Tools\HakamiqChdTool` is a good choice. Start `HakamiqChdTool.exe` from the extracted release folder.

The runtime-required package needs the Microsoft .NET 10 Desktop Runtime for Windows x64.

## Basic workflow

1. Open CHD Tool.
2. Add a supported source file or folder.
3. Review the detected input and any safety warning.
4. Choose an output folder with enough free space.
5. Select Convert, Verify, or Extract as appropriate.
6. Start the queue and review the final result for every item.

Start with one file before processing a large batch. It is easier to confirm the output location and behavior with a small first run.

## When an option is not obvious

Some options have a small circled **!** beside them. Click it and a short
explanation opens next to the option; press Esc or click anywhere outside to
close it. It only appears where the name alone does not answer what the option
does, when to use it, and whether it touches your files.

It is there on the operation mode, on the two Recompress options, on the two
History options, on the "When done" choice and on the Redump tool.

## Explorer right-click menu

Turn on **Settings > Windows > Add CHD Tool to the Explorer right-click menu**
to get:

- **Convert to CHD** on ISO, CSO, ZSO, CUE, GDI, TOC, NRG, CCD, MDS, ECM, ZIP,
  7Z and RAR files.
- **Extract CHD** and **Verify CHD** on CHD files.
- A **CHD Tool** submenu with all three on folders.

When CHD Tool is closed, an entry opens a small window instead of the full
app. It lists the selected items and starts right away with your saved
settings, then shows the result: how many finished, the space saved and the
time taken, with **Details** for the full report. Items you choose in Explorer
while it runs are added and start after the current ones. If your settings
delete the source after a verified run, the window says so and waits for
**Start**. **Stop** stops the run, and closing the window while it runs stops
it first. **Open in app** opens the full app with the items that did not
finish. To get the full app instead, turn off **Open a small window when you
choose from Explorer** under the menu option.

When CHD Tool is already open, the entries switch it to that mode and add the
selected items to its queue. While the queue is running, the items are added
when it finishes. On Windows 11 the entries are under
**Show more options**. The menu is added for your Windows account only and
needs no administrator rights. Turn the option off before you delete or move
the app folder; if you move it, start the app once from the new place to update
the entries.

## Recompress CHD files

**Tools > Recompress CHD files** makes existing CHD files smaller, for example
files made with fast or no compression. Add files or a folder (or drop them on
the list), pick a compression level and either a folder for the new files or
**Replace the original files**. For each file, CHD Tool runs `chdman copy`,
then `chdman verify`, and compares the SHA-1 values with the original. A new
file is kept only if it matches and saves at least 1%; otherwise it is deleted
and the original stays as it was.

Without Replace, nothing is overwritten:

- In another folder the new file keeps the original's name. If that name is
  already there, the file is skipped.
- In the original's own folder the new file is named
  `Game (Recompressed).chd`, then `Game (Recompressed) (2).chd`, and so on.

**Keep the new file even if it saves less than 1%** keeps a verified copy
whatever it saves, even one that is larger. It is off by default and never
replaces an original.

While a file runs, its row shows the step and the percentage of that step.
Afterwards it shows whether the file was completed, skipped or failed and why,
the original and new sizes, the space saved, the time, the integrity result and
the path of the new file.

## Xbox and Xbox 360

**Xbox > Convert Xbox games** in the sidebar opens a window for games that do
not use CHD:

- Xbox games (an ISO, including a full Redump image, or a game folder with
  `default.xbe`) become an XISO that xemu reads. A Redump image loses its video
  partition, so it is about half the size.
- Xbox 360 games (an ISO or a game folder with `default.xex`) become Games on
  Demand (GOD), which Xenia and an Xbox 360 load, or ZAR, which is much smaller
  and loads in Xenia Canary only. Choose the format in the window; the choice is
  saved.

Add files or folders (a folder with several games adds all of them), choose an
output folder and select **Start**. Each new file is checked before it is kept:
the XISO must hold the same files as the source, and a ZAR is read again by the
app and compared file by file. The originals are never changed or deleted, and an
existing output is skipped. **Stop** stops the current game and removes its
temporary files.

## History

**Tools > History** lists every finished conversion, check, extraction,
recompression and Xbox conversion: the result and its reason, the date, the time it
took, the sizes, the data check and the new file. **Show** limits the list to the
last run or to what failed or was stopped, and **Show in folder** opens the place of
the selected file.

**Export report** saves what the list shows as a CSV table for Excel or as JSON.
Turn on **Leave folder paths out of the report** before you share one; it then has
file names only.

The history stays on your computer, in `%LOCALAPPDATA%\HakamiqChdTool\History` or in
`.portable\History` in portable mode, and is never sent anywhere. It keeps
operations for 90 days, at most 10,000. Choose another time, turn off **Record
finished operations**, or use **Clear history**; none of these touches your files.

If CHD Tool closes unexpectedly during a run, the next start asks whether to add the
files that did not finish to the list again. A file cannot continue from the middle,
so it starts over, and nothing starts until you press **Start processing**. This
needs recording to be on.

## Watch folder

Turn on **Settings > Windows > Watch a folder and convert new files to CHD**
and pick an existing folder (Options will not save without one). While CHD Tool is open, each new disc image or
archive copied into that folder is converted once it is fully written (its
size has stayed the same for a few seconds and no program is still writing
it). Files that were already there, subfolders, CHD files, hidden files and
partial downloads are left alone. Output goes where your output settings say.
If the queue is busy, new files wait and start when it is free.

## Options window

Options has six tabs: General, Conversion, Performance, Windows, Redump and
Tools. Each option shows what it does under its name. The search box at the top
shows only the options that contain the text, in every tab, and opens a tab
that has a match. A problem with a folder (missing, not a full path) is shown
in red under its box, and OK stays off until it is fixed.

- **General**: subfolders, where results are saved and how they are sorted
  into folders, skipping existing output, verification, deleting the original
  after a verified result, M3U playlists and SBI files.
- **Conversion**: the target emulator, the compression and the Dreamcast
  extraction format. **Advanced** (folded; it opens by itself when one of its
  values is not the default, or when a search matches it) holds the hunk size,
  the ISO creation mode, the CHD platform profile and the chdman copy. When the
  target emulator fixes the hunk size or leaves out zstd, the option it
  overrides says so.
- **Performance**: conversion speed (Safe, Balanced, Fast, or a fixed number of
  threads), files at once, process priority, the work folder and cleanup of
  files unpacked from archives.
- **Tools**: every bundled tool with its version and whether its files still
  match the digest the app checks before running it, and CsoKit and igir with
  **Use bundled** to drop a copy you chose.

**Restore defaults** resets the options in the window only; the language,
theme, chosen tools and Redump data are kept. A chosen CsoKit or igir is saved
with Apply or OK like the other options. Incomplete output from a failed job is
always removed.

## Command line

```
HakamiqChdTool.exe [--mode convert|extract|verify] [--start] [--exit-when-done] --add <file or folder>...
```

- `--mode` picks the operation; without it the mode selected in the window is used.
- `--add` lists files and folders; relative paths are resolved against the
  current folder.
- `--start` starts processing once the items are in the queue.
- `--exit-when-done` (with `--start`) closes the app after the run. The exit
  code is 0 when every item finished or was skipped, 1 when an item failed,
  2 when the run was stopped, and 3 when there was nothing to process.

If CHD Tool is already open, the items are added to that window, and
`--exit-when-done` is ignored so your open window is not closed. Output
folders and conversion options come from Settings. A batch file example:

```
start /wait "" "C:\Tools\HakamiqChdTool\HakamiqChdTool.exe" --mode convert --start --exit-when-done --add "D:\Disc images"
echo Exit code %ERRORLEVEL%
```

## Multi-file disc images

Keep descriptor files and their tracks together. For example, add the CUE file for a CUE/BIN image and keep every referenced BIN beside it. Do not rename or move only part of a disc set.

The app refuses missing or unsafe references instead of guessing the disc layout.

## Output and queue results

Use a stable local drive when possible. Avoid protected, cloud-synced, failing, or nearly full storage for large conversions.

Each queue item ends with a distinct result such as success, failure, skip, or cancellation. An existing destination may be skipped to protect it from accidental replacement.

### Deleting the original after conversion

This is off by default (**Settings > General**). When it is on, a verified CHD is
also compared with the original before anything is deleted:

- ISO as DVD and hard-disk images: the SHA-1 of the original against the CHD.
- CUE, GDI, TOC, NRG and CD images: the tracks are read back from the CHD into the
  temporary folder and compared with the original files. This takes longer and needs
  about as much free space as the disc.

The original is kept, and the row says why, when the data differs, when the format
cannot be compared, when a track sheet has details a CHD does not store (catalog
number, ISRC, flags, more index points), when there is no room, or when an archive
has other files that were not converted.

Canceling a running job can leave a partial temporary or output file. Review the destination before retrying the same item.

## Verification and metadata

Redump or DAT information is optional and user-provided. It can help identify or compare a disc, but it does not prove that a damaged or incomplete source is safe to convert.

PS3-related detection remains experimental. Recognizing an input does not mean that conversion is supported.

## After a run

To leave a long batch running, pick **When done: sleep** or **When done: shut
down** next to the queue buttons before you start. When the run finishes, a
60-second countdown appears; **Cancel** (the default button) stops it. The
choice applies to that run only and is not saved; a stopped run never sleeps
or shuts down. Shutdown does not force other programs to close.

When a run ends, a bar above the queue shows the result: how many items
finished, failed, were skipped or cancelled, the space the conversions saved,
and how long the run took. **Details** opens the full report. The bar stays
until you close it or start the next run.

Review the result of every queue item. If an item fails repeatedly at the same point, check the source file, companion files, free space, storage health, and the displayed log before retrying.

See [Errors and logs](ERRORS.md) for common failures and the information to include in a report.

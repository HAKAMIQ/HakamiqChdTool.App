# Errors and logs

Most failures come from the source file, output folder, missing tools, or storage problems.

The app tries to catch the obvious ones early. If it stops before conversion, that is usually a safer result than producing a partial output.

## The app does not start

Extract the release ZIP before running the app, then start `HakamiqChdTool.exe` from the extracted release folder. Do not run `apphost.exe` or an executable under a repository `bin` or `obj` folder.

The runtime-required package needs the Microsoft .NET 10 Desktop Runtime for Windows x64. Use a normal writable folder such as `C:\Tools\HakamiqChdTool` rather than a protected Windows folder.

## Source read errors

CRC and I/O errors usually point to the source file, archive, drive, or storage path.

Copy the file to a local disk and try again. Network paths and failing drives turn simple jobs into noisy ones.

## Path problems

Long paths, protected folders, invalid characters, and cloud-synced folders can break external tools.

For testing, use something short:

`D:\CHDWork\Sample.iso`

## Missing track files

CUE, GDI, and TOC files refer to other files.

Keep the descriptor and track files together. If one track is missing or renamed, the job should stop.

## Unsafe CUE references

CUE files are plain text. They can reference files by name, relative path, or sometimes unsafe paths.

The app blocks references that escape the expected folder. That is not being picky; it prevents a CUE from pulling in the wrong file.

## Archive problems

ZIP, RAR, and 7Z files must open before conversion.

Password-protected, damaged, incomplete, or deeply nested archives can fail before the CHD step. Fix the archive first.

## Low space

Keep enough free space for temporary files and the final CHD.

A nearly full drive can make a normal conversion fail late. That is the worst time to discover it.

## Output already exists

The app may skip an item when the destination already exists. This protects an existing CHD or extracted image from accidental replacement.

Remove or rename the destination only after confirming that it is no longer needed.

## Tool errors

Some actions need chdman, 7-Zip, or CsoKit.

If a tool is missing, blocked by security software, or incompatible, the app should report that as a tool problem.

## A check that does not finish

chdman 0.289 can run forever on some damaged CHD files with FLAC data. It uses a processor core, reads nothing and shows no progress.

During Verify, and the check after a conversion or recompression, the app watches the chdman it started. It stops that chdman only after 60 seconds of **processor time** without one byte read and without any progress. A slow disk or a busy computer uses no processor time, so it does not count, however long it takes.

The file is then marked as failed with the reason "did not finish", and the rest of the queue goes on. This does not prove that the file is damaged. The source is never deleted or replaced after such a check.

Extracting or recompressing such a file can still stand still. Stop it with Cancel.

## Cancellation

Cancelled jobs are shown separately from failed jobs.

This is intentional. It keeps a user action from looking like data loss or a broken source.

A canceled process can leave a partial temporary or output file. Review the destination before retrying the same item.

## What to include in a report

Include:

- app version
- Windows version
- input type
- action used: Convert, Verify, or Extract
- short error text
- the relevant part of the log

Remove usernames, private paths, tokens, unrelated file names, and screenshots with private data.

## What not to attach

Do not attach games, ROMs, BIOS files, disc images, CHD files, Redump files, keys, firmware, or private dumps.

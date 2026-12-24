# Security Boundaries

This document records the architectural trust boundaries that must remain explicit
as the application evolves.

## Dependency direction

The intended dependency direction is:

`Views -> ViewModels -> QueueRun/Core workflows -> Services -> external tools and storage`

The repository verification gate enforces these rules:

- `Models` do not depend on UI, workflow-shell, or infrastructure namespaces.
- `Core` does not depend on Views, ViewModels, UI shell, QueueRun, or Startup.
- `Services` does not depend on Views, ViewModels, UI shell, QueueRun, or Startup.
- `ViewModels` do not depend directly on Views.

`Core -> Services` remains a documented transitional dependency. Its reference
count is capped by the repository gate and should be reduced incrementally by
moving contracts and neutral DTOs inward, without changing queue behavior.

## Trust boundaries

### User-selected input

File paths, archive entries, CUE references, and file names are untrusted. They
must be normalized and checked for containment and reparse-point traversal before
read, extraction, move, overwrite, or deletion.

A path check is not atomic with a later open. Header probes therefore validate the
opened handle (not a reparse point, final path equal to the validated path), and
conversions hold their source files open for reading with read sharing only until
chdman finishes (`SourceFileLease`), so they cannot be swapped, renamed or deleted
mid-job. See `docs/SECURITY_TODO_TOCTOU.md`.

CHD and CSO inputs that require header evidence are fail-closed. Wrong magic,
truncated headers, unsupported CHD versions, invalid CHD header lengths, and
unavailable probes must not be routed to conversion based on extension alone.

Archive processing is bounded by entry-count, captured-output, expanded-byte,
and free-space-reserve policies. These limits are checked before extraction,
during streamed or external extraction, and again before the output is accepted.
Disk extraction uses 7-Zip only: the bundled copy (7z.exe and 7z.dll, SHA-256
pinned) or, when that is absent, `Program Files\7-Zip` (trusted by location, with
no digest check; neither path may traverse a reparse point). SharpCompress remains a
read-only integrity fallback; if 7-Zip is unavailable or fails integrity checks,
extraction fails closed instead of switching to a weaker writer.

### Embedded and external tools

`chdman`, 7-Zip, and helper tools are process boundaries. Arguments must use
`ProcessStartInfo.ArgumentList` with `UseShellExecute = false`. The bundled
`chdman` is `Tools\chdman.exe` directly under the application directory
(`RuntimeToolService`); it must not traverse a reparse point and must match the
pinned SHA-256 digest each time its path is returned for execution. The digest
check and the process start are separate steps, so a process that can write to
the application directory could still replace the file between them; the install
directory is therefore expected to be writable only by administrators.

The Xbox tools (`xdvdfs`, `iso2god`, `zarchive` under `Tools\<tool>\win-x64`) have
no user override. `XboxToolLocator` accepts only the exact bundled path, refuses
reparse points, and compares the pinned SHA-256; `ExternalToolProcessRunner`
repeats that check immediately before the process starts. They read the
selected source, write only to a temporary folder in the chosen output folder,
and never write to or delete the source.

The bundled MAME 0.289 `chdman` requires x86-64-v2. Runtime initialization checks
the required CPUID feature bits before extracting or returning the executable.

Every external tool joins one Windows job object that ends with the app
(`ChildProcessJob`), so a crash or a forced close does not leave a tool running and
writing. The restart helper and opened links are not tools and stay outside it.

### Launch requests and the Explorer menu

Command-line arguments and requests from a second launch are untrusted.
`Startup/LaunchArgs.cs` accepts only `--mode convert|extract|verify`,
`--start`, `--exit-when-done`, `--quick` and `--add <path>...`; paths must be
absolute after resolving and free of control characters and wildcards.
`--quick` (written by the Explorer menu) only chooses the small quick window in
the first instance; it needs a mode and paths, cannot be combined with
`--start` or `--exit-when-done`, and is never sent over the pipe. The quick
window runs the paths through the same intake, queue and workflow as the main
window. A second launch hands its request to the running
instance over a named pipe (`Startup/InstanceChannel.cs`) opened with
`PipeOptions.CurrentUserOnly` and named with the user SID and session; messages
are size-bounded, versioned and validated, and a bad message is dropped. The
paths then go through normal queue intake, like dropped files.

The optional Explorer menu (`Services/Shell/ExplorerMenu.cs`) writes only under
`HKCU\Software\Classes` for the current account, never needs administrator
rights, and writes or deletes only keys whose name starts with `HakamiqChdTool`.

### CHD recompression

`Services/Recompress/ChdRecompress.cs` is the only caller of `chdman copy`
(`ChdmanCliRunner` allows `copy`, still without `--force`). The source is
leased read-only until the result is decided; the new file is written under a
temporary name next to its final path, verified, matched by SHA-1 against the
source when the source stores SHA-1 values, and moved without overwriting. In
the source's own folder the new file always gets a different, free name.
Replacing the source uses `File.Replace` and only happens when the user asks.

### Deleting a source

A converted source is deleted only when `chdman verify` passed and
`Services/Conversion/ConversionProof.cs` read all its data back from the CHD. The
proof reads descriptors with the app's own code, never chdman's, while the source
files are leased against writers. Anything it does not know, any failure and any
cancellation keep the source.

### Operation history

`Services/History` writes only under the app's data folder. It holds the paths of the
user's files, so it can be turned off and cleared, and nothing sends it anywhere.
Its lines are read as untrusted data: a line that does not parse is skipped, and an
interrupted run is only offered; the paths go through normal queue intake after the
user agrees. CSV cells that a spreadsheet would run as a formula are written as text.

### Network data

Update metadata and Redump catalogs are untrusted remote data. Downloads require
HTTPS, bounded size and time, validation before activation, and atomic replacement
of the last-known-good local copy.

Redump synchronization disables automatic redirects. It follows at most five
redirect hops and validates HTTPS, user-info, host, port, and redirect cycles
before every request is sent. It also enforces download and ZIP budgets and
rebuilds the SQLite catalog in a single transaction so a failed import cannot
activate a partial catalog.

### Local state

Configuration, caches, runtime tools, logs, and SQLite data are mutable local
state. Code must tolerate malformed data and must not treat local state as an
authorization signal.

## Cryptographic intent

SHA-256 is the minimum digest for application security and integrity decisions.
MD5 and SHA-1 values may remain only where they are identifiers required for
Redump catalog compatibility; they must never authorize execution or establish
trust.

## Maintenance priorities

1. Reduce `Core -> Services` dependencies by extracting contracts at stable seams.
2. Consolidate duplicated path-containment and reparse-point checks behind the
   existing safe-path policy in small, tested changes.
3. Keep the .NET LTS patch, direct NuGet dependencies, and bundled command-line
   tools current; run restore auditing and the full release gate after upgrades.
4. Keep the executable negative tests for archive resource-monitor failure,
   7-Zip output flooding, redirect validation, SQLite rollback, shutdown timeout,
   CUE path escape, and runtime-tool tampering whenever those seams change.
5. Keep `packages.lock.json` and the CycloneDX 1.7 SBOM synchronized; CI restores
   in locked mode and rejects a stale generated SBOM.

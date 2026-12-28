# Disk Inventory

**Inventaire** catalogues external disks into a SQLite database, to find copies, duplicates and files
that are not backed up, even when the disk is unplugged. Native apps for macOS (Swift, SwiftUI) and
Windows (C#, WPF), in French and English.

[Latest release](https://github.com/julsql/disk-inventory/releases/latest)

## Features

- Inventory of names, paths, sizes, dates, SHA-256, EXIF and video/audio metadata
- All files, disk comparison, files not copied, duplicates, search, unreadable files, statistics
- Copy to another disk, verified by SHA-256 and resumable; never overwrites
- Duplicates can be moved to the trash, only if another verified copy is on a connected disk
- Export and import of `.inventaire` files between Mac and Windows (contains paths and photo GPS
  coordinates)
- After a crash, offers at the next launch to send the call stack to the developer

The inventory modifies no file. An NTFS disk scanned on both systems appears twice (and wrongly counts
as two copies).

Details: [docs/behaviour.md](docs/behaviour.md).

## Components

- [`mac/`](mac/README.md) — macOS app and `diskinv` command line
- [`windows/`](windows/README.md) — Windows app and `diskinv` command line

## Getting started

### Prerequisites

- To use: macOS 14+ or Windows 10 (2004)+ x64
- To build: see each component

### Installation

Download from the [latest release](https://github.com/julsql/disk-inventory/releases/latest):
`Inventaire-X.Y.Z-mac.zip` or `Inventaire-X.Y.Z-windows-setup.exe` (unsigned: SmartScreen → "More
info" → "Run anyway").

## Tests

`swift test` in `mac/`, `dotnet test` in `windows/`.

## Deployment

Publishing a GitHub release tagged `X.Y.Z` (no `v`) builds both apps and attaches the signed and
notarised Mac zip and the Windows installer; installed apps then offer the update. Mac signing secrets
are set once with `mac/scripts/setup-secrets.sh path/to/certificate.p12`; Windows signing
(`WINDOWS_PFX`, `WINDOWS_PFX_PASSWORD`) is optional.

Signing setup and translations: [docs/releasing.md](docs/releasing.md).

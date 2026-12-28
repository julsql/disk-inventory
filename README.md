# Disk Inventory

A macOS app ([`mac/`](mac/README.md), Swift) and a Windows app ([`windows/`](windows/README.md), C# / WPF) with the same features, in one
monorepo. The app is called **Inventaire** and is available in French and English.

It inventories external disks (name, path, size, dates, SHA-256, EXIF, video/audio metadata) into a
SQLite database, to find copies, duplicates and files that are not backed up, even when the disk is
unplugged.

The inventory modifies no file. Your disks are only written to on demand: by the copy, which writes
to the destination disk, never touches the source and overwrites nothing, and by moving a duplicate
to the trash.

## Features

- **Views**: all files (filters, number of copies, tree by folder), comparison of two disks, files
  not copied, duplicates, search, unreadable or corrupted files.
- **Folders of this Mac and statistics**: "Scan a folder of this Mac…" inventories a folder like a
  disk. Folders of the same Mac do not count as copies of each other; the home folder's Library and
  the files left in iCloud are ignored. The "Statistics" tab shows the breakdown by type and format,
  the redundancy and the duplicates.
- **Copy to another disk**: select files or folders ("Folders" view), then "Copy to…". The copy is
  read back and compared by SHA-256, resumes where it stopped after a disk was unplugged, and lists
  the files that could not be copied ("Copies" and "Problems" views). Only inventoried files are
  copied: neither the ignored system files, nor symbolic links, nor Photos thumbnails (regenerated
  by Photos).
- **Duplicates**: folders with identical content, folders whose every file also exists elsewhere,
  then single files, with all their locations. By default only the copies on the same disk count;
  copies across disks (backups) can be added on demand.
- **Safe deletion**: from that view, a copy can be moved to the trash. It is refused if the folder
  changed since the scan, or if one of its files has no other verified copy on a connected disk.
- **Sharing**: Export / Import / AirDrop buttons (Mac) or Share (Windows). The `.inventaire` file (a
  SQLite database) can be exchanged between Mac and Windows. It contains the paths and the GPS
  coordinates of the photos.

Ignored: `.DS_Store`, `._*`, Spotlight, trashes, Time Machine, Photos thumbnails, symbolic links.
Empty files are left out of comparisons.

An exFAT or FAT32 disk is recognised as the same one on Mac and PC. An NTFS disk scanned on both
appears twice (and wrongly counts as two copies).

## Stack

| | macOS | Windows |
|---|---|---|
| Language / UI | Swift, SwiftUI | C#, .NET 10, WPF |
| Database | SQLite | SQLite |
| Packaging | `.app` (zip) | Inno Setup installer |

## Installation

Download from the [latest release](https://github.com/julsql/disk-inventory/releases/latest):

- macOS 14 or later (Apple Silicon and Intel): `Inventaire-X.Y.Z-mac.zip`
- Windows 10 (2004) / 11, x64: `Inventaire-X.Y.Z-windows-setup.exe`

Without a signing certificate, SmartScreen warns on the first Windows installation
("More info" → "Run anyway").

## Build from source

| | macOS | Windows |
|---|---|---|
| Prerequisites | macOS 14+, Xcode (Swift 5.10+) | .NET 10 SDK, Inno Setup 6 |
| Build | `mac/scripts/build-app.sh --install` | `windows\build.ps1` |
| Tests | `cd mac && swift test` | `cd windows && dotnet test` |
| Command line | `swift run -c release diskinv scan [--verify] /Volumes/Disk` (from `mac/`) | `dotnet run -c Release --project src/diskinv -- scan [--verify] E:\` (from `windows/`) |
| Database | `~/Library/Application Support/DiskInventory/` | `%LOCALAPPDATA%\DiskInventory\` |

`build-app.sh` builds `mac/dist/Inventaire.app`; `--install` also copies it to `~/Applications`. It
reads the optional `VERSION`, `UNIVERSAL=1` (Apple Silicon + Intel) and `SIGN_IDENTITY` (Developer
ID) variables. `build.ps1` accepts `-Version X.Y.Z` and writes the installer to `windows\dist\`.

## Translations

The texts are written in French in the code. The English texts are in `mac/assets/en.lproj/`, shared
with Windows; the ones specific to Windows are in `windows/assets/en.strings`.

## CI and releases

On every pull request and push to `main`, CI runs the tests and builds both apps, and starts the
Windows app to render each view.

To publish a version, on GitHub: Releases → "Draft a new release" → create the tag `X.Y.Z` (without
`v`), write the description, publish. GitHub Actions tests and builds both apps, then attaches the
Mac zip (Apple Silicon and Intel, signed and notarised) and the Windows installer to the release.
Installed apps then show the description at launch, with a button to update.

One-time setup:

1. Create the certificate: Xcode → Settings → Accounts → Manage Certificates → "+" →
   Developer ID Application.
2. Export it as `.p12`: Keychain Access → My Certificates → right click → Export.
3. Create an app-specific password on account.apple.com.
4. From `mac/`, run `./scripts/setup-secrets.sh path/to/certificate.p12`, then delete the `.p12`.

Windows (optional): `WINDOWS_PFX` (base64 signing certificate) and `WINDOWS_PFX_PASSWORD` secrets.
A signed app then only accepts updates signed the same way.

## Crash reports

On the launch following a crash (read from the macOS reports or the Windows event log), the app shows
the call stack and offers to send it to the developer (`https://grafana.julsql.fr/crash-report`,
Grafana email alert).

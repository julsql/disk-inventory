# Inventaire for macOS

macOS app (Swift, SwiftUI) of [Disk Inventory](../README.md), with its `diskinv` command line. The
shared logic is in the `DiskCore` target.

## Prerequisites

macOS 14 or later and Xcode (Swift 5.10+).

## Run

From `mac/`:

```bash
scripts/build-app.sh             # builds dist/Inventaire.app
scripts/build-app.sh --install   # also copies it to ~/Applications
swift run -c release diskinv scan [--verify] /Volumes/Disk
```

`build-app.sh` reads the optional `VERSION`, `UNIVERSAL=1` (Apple Silicon + Intel) and
`SIGN_IDENTITY` (Developer ID) variables. The database is in
`~/Library/Application Support/DiskInventory/`.

## Tests

```bash
swift test
```

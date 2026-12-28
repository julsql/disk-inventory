# Inventaire for macOS

macOS app (Swift, SwiftUI) of [Disk Inventory](../README.md), with its `diskinv` command line.

## Features

- Same features as the Windows app, plus AirDrop sharing

## Getting started

### Prerequisites

macOS 14 or later and Xcode (Swift 5.10+).

### Installation

From `mac/`:

```bash
scripts/build-app.sh --install   # builds dist/Inventaire.app and copies it to ~/Applications
```

### Run

Open the installed app, or without `--install`, `dist/Inventaire.app`.

## Configuration

Optional build variables: `VERSION`, `UNIVERSAL=1` (Apple Silicon + Intel), `SIGN_IDENTITY`
(Developer ID). The database is in `~/Library/Application Support/DiskInventory/`.

## Usage

```bash
swift run -c release diskinv scan [--verify] /Volumes/Disk
```

## Tests

```bash
swift test
```

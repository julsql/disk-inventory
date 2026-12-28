# Inventaire for Windows

Windows app (C#, WPF) of [Disk Inventory](../README.md), with its `diskinv` command line.

## Features

- Same features as the [macOS app](../mac/README.md); English texts are shared with it
  (`mac/assets/en.lproj/`, plus `assets/en.strings`)

## Getting started

### Prerequisites

Windows 10 (2004) or later x64, .NET 10 SDK, and Inno Setup 6 to build the installer.

### Installation

From `windows\`:

```powershell
.\build.ps1        # installer in dist\ (accepts -Version X.Y.Z)
```

### Run

```powershell
dotnet run --project src/DiskInventory
```

## Configuration

The database is in `%LOCALAPPDATA%\DiskInventory\`.

## Usage

```powershell
dotnet run -c Release --project src/diskinv -- scan [--verify] E:\
```

## Tests

```powershell
dotnet test
```

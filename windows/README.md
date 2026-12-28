# Inventaire for Windows

Windows app (C#, .NET 10, WPF) of [Disk Inventory](../README.md), with its `diskinv` command line.
The shared logic is in `src/DiskCore`.

## Prerequisites

Windows 10 (2004) or later, x64, the .NET 10 SDK, and Inno Setup 6 to build the installer.

## Run

From `windows\`:

```powershell
dotnet run --project src/DiskInventory
dotnet run -c Release --project src/diskinv -- scan [--verify] E:\
.\build.ps1                       # installer in dist\ (accepts -Version X.Y.Z)
```

The database is in `%LOCALAPPDATA%\DiskInventory\`. The English texts are shared with the
[macOS app](../mac/README.md) (`mac/assets/en.lproj/`); the Windows-specific ones are in
`assets/en.strings`.

## Tests

```powershell
dotnet test
```

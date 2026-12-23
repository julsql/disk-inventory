# Construit dist\Inventaire-<version>-windows-setup.exe (Windows, avec .NET 10 et Inno Setup 6).
# Signature facultative : variables WINDOWS_PFX (base64) et WINDOWS_PFX_PASSWORD.
param([string]$Version = "1.0.0")
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot

Remove-Item publish, dist -Recurse -Force -ErrorAction Ignore
dotnet publish src/DiskInventory -c Release -r win-x64 --self-contained -p:Version=$Version -o publish

function Sign($file) {
    if (-not $env:WINDOWS_PFX) { return }
    $pfx = Join-Path ([IO.Path]::GetTempPath()) "signing.pfx"
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:WINDOWS_PFX))
    try {
        $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
            Sort-Object FullName | Select-Object -Last 1
        & $signtool sign /f $pfx /p $env:WINDOWS_PFX_PASSWORD /fd SHA256 `
            /tr http://timestamp.digicert.com /td SHA256 $file
    } finally { Remove-Item $pfx }
}

Sign publish/Inventaire.exe
$iscc = (Get-Command iscc -ErrorAction Ignore).Source
if (-not $iscc) { $iscc = (Resolve-Path "${env:ProgramFiles(x86)}\Inno Setup *\ISCC.exe")[-1].Path }
& $iscc /DVersion=$Version "/DSource=$PSScriptRoot\publish" installer\inventaire.iss
Sign "dist/Inventaire-$Version-windows-setup.exe"

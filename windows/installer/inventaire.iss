; ISCC /DVersion=1.2.3 /DSource=chemin\du\publish inventaire.iss
[Setup]
AppId=fr.julsql.disk-inventory
AppName=Inventaire
AppVersion={#Version}
AppPublisher=julsql
VersionInfoVersion={#Version}
VersionInfoProductTextVersion={#Version}
DefaultDirName={autopf}\Inventaire
DisableProgramGroupPage=yes
; Installation par utilisateur : ni l'installation ni les mises à jour ne demandent les droits admin.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
ChangesAssociations=yes
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\Inventaire.exe
OutputDir=..\dist
OutputBaseFilename=Inventaire-{#Version}-windows-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Inventaire"; Filename: "{app}\Inventaire.exe"

[Registry]
Root: HKA; Subkey: "Software\Classes\.inventaire"; ValueType: string; ValueData: "fr.julsql.inventaire"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\fr.julsql.inventaire"; ValueType: string; ValueData: "Inventaire de disques"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\fr.julsql.inventaire\DefaultIcon"; ValueType: string; ValueData: "{app}\Inventaire.exe,0"
Root: HKA; Subkey: "Software\Classes\fr.julsql.inventaire\shell\open\command"; ValueType: string; ValueData: """{app}\Inventaire.exe"" ""%1"""

[Run]
Filename: "{app}\Inventaire.exe"; Description: "{cm:LaunchProgram,Inventaire}"; Flags: nowait postinstall skipifsilent
; Mise à jour silencieuse : l'app est relancée.
Filename: "{app}\Inventaire.exe"; Flags: nowait; Check: WizardSilent

[Code]
// Attend la fermeture de l'app (mise à jour lancée par elle-même).
function InitializeSetup: Boolean;
var
  Attempt: Integer;
begin
  Attempt := 0;
  while CheckForMutexes('fr.julsql.disk-inventory') and (Attempt < 100) do
  begin
    Sleep(200);
    Attempt := Attempt + 1;
  end;
  Result := not CheckForMutexes('fr.julsql.disk-inventory');
  if not Result then
    SuppressibleMsgBox('Fermez Inventaire puis relancez l''installation.', mbError, MB_OK, IDOK);
end;

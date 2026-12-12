; Instalador de Nebula Director. Lo compila tools\release.ps1 con ISCC:
;   ISCC /DAppVersion=1.0.0 /DOrigen=<carpeta con NebulaDirector.exe> /DSalida=<carpeta> /DRaiz=<raiz del repo> NebulaDirector.iss
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Origen
  #error Falta /DOrigen=<carpeta con NebulaDirector.exe>
#endif
#ifndef Salida
  #define Salida "."
#endif
#ifndef Raiz
  #define Raiz ".."
#endif

; LICENSE en UTF-8 con BOM para que el asistente muestre bien los acentos (release.ps1 genera la copia)
#ifndef Licencia
  #define Licencia Raiz + "\LICENSE"
#endif

[Setup]
AppId={{6E2B7C1A-4D53-4F0B-9A5E-8C3D1B7F2A64}
AppName=Nebula Director
AppVersion={#AppVersion}
AppVerName=Nebula Director {#AppVersion}
AppPublisher=Nebula Director
AppPublisherURL=https://nebuladirector.com
AppSupportURL=https://nebuladirector.com
AppUpdatesURL=https://nebuladirector.com
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Nebula Director
DefaultGroupName=Nebula Director
DisableProgramGroupPage=yes
LicenseFile={#Licencia}
OutputDir={#Salida}
OutputBaseFilename=NebulaDirector-Setup-{#AppVersion}-x64
SetupIconFile={#Raiz}\src\NebulaDirector.App\Recursos\nebula.ico
UninstallDisplayIcon={app}\NebulaDirector.exe
UninstallDisplayName=Nebula Director
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1607 / Server 2016 (10.0.14393) o mas nuevo
MinVersion=10.0.14393
PrivilegesRequired=admin
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
#ifdef Firmar
SignTool=firmar
SignedUninstaller=yes
#endif

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
spanish.NetFxAviso=Este equipo tiene .NET Framework %1 (release %2). Nebula Director necesita 4.7.2 o mas nuevo para leer los discos (en Windows Server 2016 de fabrica viene uno mas viejo). Podes instalar igual, pero actualizalo desde https://dotnet.microsoft.com/download/dotnet-framework antes de usar el programa.
english.NetFxAviso=This computer has .NET Framework release %2. Nebula Director needs 4.7.2 or newer to read the disks (a stock Windows Server 2016 ships an older one). You can install anyway, but update it from https://dotnet.microsoft.com/download/dotnet-framework before using the program.
spanish.IconoEscritorio=Crear un acceso directo en el escritorio
english.IconoEscritorio=Create a desktop shortcut

[Tasks]
Name: "desktopicon"; Description: "{cm:IconoEscritorio}"; Flags: unchecked

[Files]
Source: "{#Origen}\NebulaDirector.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Raiz}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Raiz}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Nebula Director"; Filename: "{app}\NebulaDirector.exe"
Name: "{autodesktop}\Nebula Director"; Filename: "{app}\NebulaDirector.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NebulaDirector.exe"; Description: "{cm:LaunchProgram,Nebula Director}"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
// .NET Framework 4.x del sistema (HKLM\...\NDP\v4\Full\Release). Si no se puede leer, no se avisa.
function InitializeSetup(): Boolean;
var
  Release: Cardinal;
  Nombre: String;
begin
  Result := True;
  if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
  begin
    if (Release > 0) and (Release < 461808) then
    begin
      Nombre := '4.x';
      if Release < 460798 then Nombre := '4.6.x';
      if not WizardSilent() then
        MsgBox(FmtMessage(CustomMessage('NetFxAviso'), [Nombre, IntToStr(Release)]), mbInformation, MB_OK);
    end;
  end;
end;

; Recette Inno Setup de dist\Ready-Or-Not-Better-Presence-Setup.exe, compilée par installer\build.ps1.
;
; Installe pour l'utilisateur courant, sans droits d'administrateur, dans %LOCALAPPDATA%\Programs.
; Relancé, l'installateur met à jour : l'app en cours se ferme d'abord et config.json est gardé.
;
; Garder ce fichier en UTF-8 avec BOM, sinon Inno Setup lit mal les accents.

#define AppName "Ready Or Not Better Presence"
#define FileName "Ready-Or-Not-Better-Presence"
#define Repository "https://github.com/TheUnknownMurda/Ready-Or-Not-Better-Presence"
#ifndef Stage
  #define Stage SourcePath + "..\build\app"
#endif
#define Exe "RonPresence.exe"
#define Version GetStringFileInfo(Stage + "\" + Exe, "ProductVersion")

[Setup]
; Reconnaît le programme d'une version à l'autre : ne jamais le changer
AppId={{FA5DBD2D-645F-4DC1-8622-180ACED51384}
AppName={#AppName}
AppVersion={#Version}
AppVerName={#AppName} {#Version}
AppPublisher=TheUnknownMurda
AppPublisherURL=https://github.com/TheUnknownMurda
AppSupportURL={#Repository}/issues
AppUpdatesURL={#Repository}/releases/latest
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\app.ico
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#Exe}
SetupLogging=yes
OutputDir=..\dist
OutputBaseFilename={#FileName}-Setup
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Messages]
WelcomeLabel2=Cet assistant va installer [name/ver] sur votre ordinateur.%n%nVotre profil Discord montrera où vous en êtes dans Ready or Not, en direct : la mission, les suspects, les objectifs, votre escouade et la note finale. Le jeu est seulement lu : rien n'y est modifié.
FinishedLabel=[name] est installé.%n%nLancez Ready or Not avec Discord ouvert : votre profil se met à jour tout seul. Un clic droit sur l'icône près de l'horloge donne accès aux réglages.

[CustomMessages]
StartupTask=Démarrer avec Windows (conseillé : l'app attend le jeu sans presque rien consommer)
StillRunning=[name] est encore ouvert.%n%nFaites un clic droit sur son icône près de l'horloge, choisissez « Quitter », puis recommencez.
DeleteSettings=Supprimer aussi vos réglages (config.json) et le journal ?%n%nGardez-les si vous pensez réinstaller le programme.

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Fichiers .NET d'une version précédente
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#Stage}\*"; Excludes: "config.json"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "{#Stage}\config.json"; DestDir: "{app}"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\LICENSE"; DestDir: "{app}\licenses"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#Exe}"; Tasks: desktopicon

[Registry]
; La même valeur que « Démarrer avec Windows » dans le menu de l'icône (src\Program.cs)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "RonPresence"; ValueData: """{app}\{#Exe}"" --background"; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "RonPresence"; Flags: deletevalue; Tasks: not startup

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  EVENT_MODIFY_STATE = 2;
  RunningMutex = 'Local\RonPresence';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'RonPresence';

var
  StartupShown: Boolean;

function OpenEvent(Access: Cardinal; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

// Demande à l'app de se fermer, ce qui efface aussi la carte Discord, et attend qu'elle l'ait fait.
function StopApp: Boolean;
var
  Event: THandle;
  Tries: Integer;
begin
  Event := OpenEvent(EVENT_MODIFY_STATE, False, 'Local\RonPresence.Quit');
  if Event <> 0 then
  begin
    SetEvent(Event);
    CloseHandle(Event);
  end;
  Tries := 0;
  while CheckForMutexes(RunningMutex) and (Tries < 100) do
  begin
    Sleep(100);
    Tries := Tries + 1;
  end;
  if Tries > 0 then
    Sleep(500); // Windows libère les fichiers juste après
  Result := not CheckForMutexes(RunningMutex);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not StopApp then
  begin
    Result := CustomMessage('StillRunning');
    StringChangeEx(Result, '[name]', '{#AppName}', True);
  end;
end;

// Mise à jour : la case montre le choix en cours, peut-être changé depuis le menu de l'icône.
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpSelectTasks) and not StartupShown then
  begin
    StartupShown := True;
    if FileExists(ExpandConstant('{app}\{#Exe}')) and not RegValueExists(HKCU, RunKey, RunValue) then
      WizardSelectTasks('!startup');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  App, Command: String;
begin
  App := ExpandConstant('{app}');
  if CurUninstallStep = usUninstall then
  begin
    StopApp;
    if RegQueryStringValue(HKCU, RunKey, RunValue, Command) and (Pos(Lowercase(App + '\'), Lowercase(Command)) > 0) then
      RegDeleteValue(HKCU, RunKey, RunValue);
  end;
  if (CurUninstallStep = usPostUninstall) and FileExists(App + '\config.json') then
    if SuppressibleMsgBox(CustomMessage('DeleteSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    begin
      DeleteFile(App + '\config.json');
      DeleteFile(App + '\ron-presence.log');
      RemoveDir(App);
    end;
end;

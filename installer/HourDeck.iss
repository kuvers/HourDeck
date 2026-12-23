; HourDeck — Windows Installer Script (Inno Setup 6)
; Created by Kuvers
; Copyright (c) 2026 Kuvers. All rights reserved.

#ifndef MyAppVersion
  #define MyAppVersion "1.0.1"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish-installer"
#endif

#define MyAppName "HourDeck"
#define MyAppPublisher "Kuvers"
#define MyAppExeName "HourDeck.exe"

[Setup]
AppId={{8F4E2D91-6B3A-4C7E-9A15-3D2C8E4B7A10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (c) 2026 Kuvers. All rights reserved.
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
UsePreviousAppDir=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableWelcomePage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
WizardStyle=modern
SetupIconFile=..\HourDeck\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
OutputDir=..\release-pkg
OutputBaseFilename=HourDeck-Setup
Compression=lzma2/ultra64
SolidCompression=yes
AppMutex=Local\HourDeck_SingleInstance_v1
CloseApplications=yes
CloseApplicationsFilter=HourDeck.exe,*.dll
RestartApplications=no
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
SetupWindowTitle=HourDeck Setup
english.WelcomeLabel1=HourDeck Setup
english.WelcomeLabel2=Install HourDeck on your Windows PC.%n%nThis wizard will install [name/ver] into your user folder without requiring administrator privileges. Your existing accounts and settings will be preserved during updates.
russian.WelcomeLabel1=HourDeck Setup
russian.WelcomeLabel2=Установите HourDeck на ваш ПК с Windows.%n%nМастер установит [name/ver] в папку пользователя без прав администратора. При обновлении все аккаунты и настройки сохраняются.

[CustomMessages]
english.UninstallRemoveDataPrompt=Do you also want to delete your saved HourDeck settings, account list, and logs?%n%nFolder: %1%n%nChoose "No" if you plan to reinstall or update HourDeck later.
russian.UninstallRemoveDataPrompt=Удалить также сохранённые настройки HourDeck, список аккаунтов и логи?%n%nПапка: %1%n%nВыберите «Нет», если планируете переустановить или обновить HourDeck позже.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Remove previous binaries and runtime libraries before copying new self-contained files
; to prevent stale DLL conflicts during upgrades. User data in %AppData%\HourDeck is never touched.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.exe"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.pdb"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\{#MyAppName}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Flags: nowait; Check: ShouldRelaunchSilent

[Code]
function ShouldRelaunchSilent(): Boolean;
begin
  Result := WizardSilent and (Pos('/RELAUNCH', Uppercase(GetCmdTail)) > 0);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
  PromptText: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Remove per-user Windows startup entry if it was enabled in HourDeck
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'HourDeck');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PureIdle');

    if not UninstallSilent then
    begin
      DataDir := ExpandConstant('{userappdata}\HourDeck');
      if DirExists(DataDir) then
      begin
        PromptText := FmtMessage(CustomMessage('UninstallRemoveDataPrompt'), [DataDir]);
        if MsgBox(PromptText, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        begin
          DelTree(DataDir, True, True, True);
        end;
      end;
    end;
  end;
end;

#define MyAppName "QuanLyHoSo Server"
#define MyAppPublisher "QuanLyHoSo"
#define MyAppExeName "QuanLyHoSo.Server.exe"
#define ServerPort "5055"

[Setup]
AppId={{9E20A971-E090-4C76-BECE-0912F9CF2868}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\QuanLyHoSo Server
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=QuanLyHoSo-Server-Setup-{#AppVersion}-win-x64
SetupIconFile={#IconPath}
Compression=lzma
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "http"; Description: "HTTP only (TCP 5055)"; GroupDescription: "Client connections:"; Flags: exclusive
Name: "smb"; Description: "SMB named pipes only (requires existing Windows network permissions)"; GroupDescription: "Client connections:"; Flags: exclusive unchecked
Name: "both"; Description: "HTTP and SMB named pipes"; GroupDescription: "Client connections:"; Flags: exclusive unchecked
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "Start QuanLyHoSo Server when I sign in to Windows"; GroupDescription: "Startup:"

[Dirs]
Name: "{commonappdata}\QuanLyHoSo\Data"; Permissions: users-modify
Name: "{commonappdata}\QuanLyHoSo\Logs"; Permissions: users-modify

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "{code:ConnectionArgs} --database ""{commonappdata}\QuanLyHoSo\Data\quanlyhoso.db"" --log-folder ""{commonappdata}\QuanLyHoSo\Logs"""
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "{code:ConnectionArgs} --database ""{commonappdata}\QuanLyHoSo\Data\quanlyhoso.db"" --log-folder ""{commonappdata}\QuanLyHoSo\Logs"""; Tasks: desktopicon
Name: "{commonstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "{code:ConnectionArgs} --database ""{commonappdata}\QuanLyHoSo\Data\quanlyhoso.db"" --log-folder ""{commonappdata}\QuanLyHoSo\Logs"""; Tasks: startup

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "http delete urlacl url=http://+:{#ServerPort}/"; Tasks: http or both; Flags: runhidden waituntilterminated; StatusMsg: "Updating URL permissions..."
Filename: "{sys}\netsh.exe"; Parameters: "http add urlacl url=http://+:{#ServerPort}/ sddl=""D:(A;;GX;;;BU)"""; Tasks: http or both; Flags: runhidden waituntilterminated; StatusMsg: "Registering the Server URL..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""QuanLyHoSo Server TCP {#ServerPort}"""; Tasks: http or both; Flags: runhidden waituntilterminated; StatusMsg: "Updating Windows Firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""QuanLyHoSo Server TCP {#ServerPort}"" dir=in action=allow protocol=TCP localport={#ServerPort} remoteip=localsubnet profile=any"; Tasks: http or both; Flags: runhidden waituntilterminated; StatusMsg: "Opening Windows Firewall port {#ServerPort}..."
Filename: "{app}\{#MyAppExeName}"; Parameters: "{code:ConnectionArgs} --database ""{commonappdata}\QuanLyHoSo\Data\quanlyhoso.db"" --log-folder ""{commonappdata}\QuanLyHoSo\Logs"""; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""QuanLyHoSo Server TCP {#ServerPort}"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveFirewallRule"
Filename: "{sys}\netsh.exe"; Parameters: "http delete urlacl url=http://+:{#ServerPort}/"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveUrlAcl"

[Code]
function ConnectionArgs(Param: string): string;
begin
  if WizardIsTaskSelected('smb') then
    Result := '--url smb://localhost/QuanLyHoSo'
  else if WizardIsTaskSelected('both') then
    Result := '--url http://0.0.0.0:{#ServerPort} --with-smb'
  else
    Result := '--url http://0.0.0.0:{#ServerPort}';
end;

#define AppName "sc助手"
#define Publisher "shecong"
#define ProjectUrl "https://github.com/shecong/LOL-GameAssistant"

[Setup]
AppId={{79768BC4-A36C-443F-A52A-10513520C82B}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#ProjectUrl}
AppSupportURL={#ProjectUrl}/issues
AppUpdatesURL={#ProjectUrl}/releases
AppCopyright=Copyright © 2026 shecong and project contributors
VersionInfoCopyright=Copyright © 2026 shecong and project contributors
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#Publisher}
VersionInfoDescription=sc Assistant Setup
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
UsePreviousAppDir=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\LOL-GameAssistant\Resources\Brand\sc-icon.ico
PrivilegesRequired=admin
#if RuntimeArch == "x86"
ArchitecturesAllowed=x86compatible
#elif RuntimeArch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
#error "RuntimeArch must be x86 or x64."
#endif
MinVersion=10.0.19041
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDirectory}
OutputBaseFilename=sc-assistant-setup-{#AppVersion}-win-{#RuntimeArch}

[Languages]
Name: "chinesesimp"; MessagesFile: "{#ChineseMessages}"; InfoBeforeFile: "copyright.zh-CN.txt"
Name: "english"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "copyright.en.txt"

[Messages]
chinesesimp.WizardInfoBefore=版权声明
english.WizardInfoBefore=Copyright Notice

[CustomMessages]
chinesesimp.CreateDesktopShortcut=创建桌面快捷方式
english.CreateDesktopShortcut=Create a desktop shortcut
chinesesimp.LaunchAssistant=启动 {#AppName}
english.LaunchAssistant=Launch sc Assistant
chinesesimp.RuntimeTitle=正在准备 .NET 桌面运行时
english.RuntimeTitle=Preparing the .NET Desktop Runtime
chinesesimp.RuntimeDescription=本机缺少所需版本，正在从微软下载并校验。
english.RuntimeDescription=The required version is missing. Setup is downloading and verifying it from Microsoft.
chinesesimp.RuntimeFailed=无法准备 .NET 11 桌面运行时（{#RuntimeArch}）。请检查网络，或从微软安装运行时后重试。%n%n%1
english.RuntimeFailed=Setup could not prepare the .NET 11 Desktop Runtime ({#RuntimeArch}). Check your connection or install the runtime from Microsoft and try again.%n%n%1
chinesesimp.RuntimeExitCode=运行时安装程序返回错误 %1。
english.RuntimeExitCode=The runtime installer returned error %1.
chinesesimp.RuntimeMissing=仍未检测到架构匹配的完整运行时。请检查 DOTNET_ROOT 环境变量及桌面运行时安装目录。
english.RuntimeMissing=The runtime is still missing, incomplete or for the wrong architecture. Check the DOTNET_ROOT variables and the Desktop Runtime installation directory.
chinesesimp.RuntimePolicy=当前 DOTNET_ROLL_FORWARD 策略与助手不兼容。请取消该环境变量或设为 Minor 或 LatestPatch，再重新启动安装程序。
english.RuntimePolicy=The current DOTNET_ROLL_FORWARD setting is unsupported. Unset it or use Minor or LatestPatch, then restart Setup.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopShortcut}"

[InstallDelete]
; Only retire files shipped by previous assistant installers. Pengu's live plugins are managed separately.
Type: files; Name: "{app}\Tools\PenguPlugin\index.js"
Type: files; Name: "{app}\Tools\PenguPlugin\pengu.yml"
Type: files; Name: "{app}\Tools\PenguPlugin\README.md"
Type: dirifempty; Name: "{app}\Tools\PenguPlugin"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "copyright.zh-CN.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "copyright.en.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchAssistant}"; Flags: nowait postinstall skipifsilent; Check: CanLaunchAssistant

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\LOL-GameAssistant\runtime"

[Code]
var
  RuntimePage: TDownloadWizardPage;
  RuntimeRestartRequired: Boolean;

{ Match InstalledUpdateChannel. Select the latest release before checking its
  files, so a damaged newer version cannot be hidden by an older installation. }
function ParseRelease(const Name: String; var Major, Minor, Patch: Integer): Boolean;
var
  I: Integer;
  Tail: String;
begin
  Result := False;
  I := Pos('.', Name);
  if I < 2 then Exit;
  Major := StrToIntDef(Copy(Name, 1, I - 1), -1);
  Tail := Copy(Name, I + 1, Length(Name));
  I := Pos('.', Tail);
  if I < 2 then Exit;
  Minor := StrToIntDef(Copy(Tail, 1, I - 1), -1);
  Patch := StrToIntDef(Copy(Tail, I + 1, Length(Tail)), -1);
  Result := (Major >= 0) and (Minor >= 0) and (Patch >= 0) and
    (IntToStr(Major) + '.' + IntToStr(Minor) + '.' + IntToStr(Patch) = Name);
end;

function LatestRuntimeDir(const Parent: String; MinPatch: Integer; AllowNewerHost: Boolean;
  var SelectedPatch: Integer): String;
var
  Entry: TFindRec;
  Major, Minor, Patch, BestMajor, BestMinor: Integer;
begin
  Result := '';
  BestMajor := 11;
  BestMinor := 0;
  SelectedPatch := MinPatch;
  if not FindFirst(Parent + '\*', Entry) then Exit;
  try
    repeat
      if ((Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
        ParseRelease(Entry.Name, Major, Minor, Patch) and
        (AllowNewerHost or ((Major = 11) and (Minor = 0))) and
        ((Major > BestMajor) or ((Major = BestMajor) and
          ((Minor > BestMinor) or ((Minor = BestMinor) and (Patch >= SelectedPatch))))) then begin
        Result := Parent + '\' + Entry.Name + '\';
        BestMajor := Major;
        BestMinor := Minor;
        SelectedPatch := Patch;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

{ Read only the DOS and PE headers. Never load runtime binaries into Setup. }
function MatchesRuntimeMachine(const FileName: String): Boolean;
var
  Stream: TFileStream;
  Header: AnsiString;
  Offset, Machine, Magic: Integer;
begin
  Result := False;
  if not FileExists(FileName) then Exit;
  try
    Stream := TFileStream.Create(FileName, fmOpenRead or fmShareDenyNone);
    try
      SetLength(Header, 64);
      Stream.ReadBuffer(Header, Length(Header));
      if (Ord(Header[1]) <> $4D) or (Ord(Header[2]) <> $5A) or (Ord(Header[64]) >= $80) then Exit;
      Offset := Ord(Header[61]) + (Ord(Header[62]) shl 8) +
        (Ord(Header[63]) shl 16) + (Ord(Header[64]) shl 24);
      if (Offset < 64) or (Offset > Stream.Size - 26) then Exit;
      Stream.Seek(Offset, 0);
      SetLength(Header, 26);
      Stream.ReadBuffer(Header, Length(Header));
      if (Ord(Header[1]) <> $50) or (Ord(Header[2]) <> $45) or
        (Ord(Header[3]) <> 0) or (Ord(Header[4]) <> 0) then Exit;
      Machine := Ord(Header[5]) + (Ord(Header[6]) shl 8);
      Magic := Ord(Header[25]) + (Ord(Header[26]) shl 8);
#if RuntimeArch == "x86"
      Result := (Machine = $014C) and (Magic = $010B);
#else
      Result := (Machine = $8664) and (Magic = $020B);
#endif
    finally
      Stream.Free;
    end;
  except
    Log('Cannot read .NET runtime file ' + FileName + ' (' + GetExceptionMessage + ')');
  end;
end;

function HasDesktopRuntimeAt(const Root: String): Boolean;
var
  Base, Desktop, Core, Host: String;
  DesktopPatch, OtherPatch: Integer;
begin
  Result := False;
  Base := Root;
  StringChangeEx(Base, '/', '\', True);
  if Length(Base) < 3 then Exit;
  if (Copy(Base, 1, 2) <> '\\') and
    ((Copy(Base, 2, 2) <> ':\') or (Pos(Uppercase(Copy(Base, 1, 1)), 'ABCDEFGHIJKLMNOPQRSTUVWXYZ') = 0)) then Exit;
  Base := AddBackslash(Base);
  Desktop := LatestRuntimeDir(Base + 'shared\Microsoft.WindowsDesktop.App', {#RuntimeMinimumPatch}, False, DesktopPatch);
  if Desktop = '' then Exit;
  if not FileExists(Desktop + 'System.Windows.Forms.dll') or
    not FileExists(Desktop + 'PresentationFramework.dll') then Exit;
  Core := LatestRuntimeDir(Base + 'shared\Microsoft.NETCore.App', DesktopPatch, False, OtherPatch);
  if Core = '' then Exit;
  if not FileExists(Core + 'hostpolicy.dll') then Exit;
  Host := LatestRuntimeDir(Base + 'host\fxr', {#RuntimeMinimumPatch}, True, OtherPatch);
  if Host = '' then Exit;
  Result := MatchesRuntimeMachine(Core + 'coreclr.dll') and MatchesRuntimeMachine(Host + 'hostfxr.dll');
end;

function HasDesktopRuntime: Boolean;
var
  Root: String;
begin
  Root := GetEnv('DOTNET_ROOT_' + Uppercase('{#RuntimeArch}'));
#if RuntimeArch == "x86"
  if (Root = '') and IsWin64 then Root := GetEnv('DOTNET_ROOT(x86)');
#endif
  if Root = '' then Root := GetEnv('DOTNET_ROOT');
  if Root <> '' then begin
    Result := HasDesktopRuntimeAt(Root);
    Exit;
  end;
  if not RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\{#RuntimeArch}', 'InstallLocation', Root) then begin
    Root := ExpandConstant('{autopf}\dotnet');
#if RuntimeArch == "x64"
    if IsArm64 then Root := Root + '\x64';
#endif
  end;
  Result := HasDesktopRuntimeAt(Root);
end;

procedure InitializeWizard;
begin
  RuntimePage := CreateDownloadPage(CustomMessage('RuntimeTitle'), CustomMessage('RuntimeDescription'), nil);
  RuntimePage.ShowBaseNameInsteadOfUrl := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  Policy: String;
begin
  Result := '';
  Policy := Uppercase(GetEnv('DOTNET_ROLL_FORWARD'));
  if (Policy <> '') and (Policy <> 'MINOR') and (Policy <> 'LATESTPATCH') then begin
    Result := CustomMessage('RuntimePolicy');
    Exit;
  end;
  if HasDesktopRuntime then begin
    Log('Compatible .NET Desktop Runtime already installed.');
    Exit;
  end;
  RuntimePage.Clear;
  RuntimePage.Add('{#RuntimeUrl}', '{#RuntimeInstaller}', '{#RuntimeSha256}');
  RuntimePage.Show;
  try
    try
      RuntimePage.Download;
      if not Exec(ExpandConstant('{tmp}\{#RuntimeInstaller}'), '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then begin
        Result := FmtMessage(CustomMessage('RuntimeFailed'), [SysErrorMessage(ExitCode)]);
        Exit;
      end;
      if ExitCode = 3010 then begin
        RuntimeRestartRequired := True;
        Exit;
      end;
      if ExitCode <> 0 then begin
        Result := FmtMessage(CustomMessage('RuntimeFailed'), [FmtMessage(CustomMessage('RuntimeExitCode'), [IntToStr(ExitCode)])]);
        Exit;
      end;
      if not HasDesktopRuntime then
        Result := FmtMessage(CustomMessage('RuntimeFailed'), [CustomMessage('RuntimeMissing')]);
    except
      Result := FmtMessage(CustomMessage('RuntimeFailed'), [GetExceptionMessage]);
    end;
  finally
    RuntimePage.Hide;
  end;
end;

function NeedRestart: Boolean;
begin
  Result := RuntimeRestartRequired;
end;

function CanLaunchAssistant: Boolean;
begin
  Result := not RuntimeRestartRequired;
end;

#define MyAppName "SelectionAssistant"
#define MyAppVersion "1.1.0"
#define MyAppExeName "SelectionAssistant.exe"

[Setup]
AppId={{EC8E7A57-2BC8-4B91-9B92-602D34BE40E6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={localappdata}\Programs\SelectionAssistant
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\outputs
OutputBaseFilename=SelectionAssistant-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=no
RestartApplications=no
VersionInfoVersion=1.1.0.0

[Files]
Source: "..\work\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteLocalData: Boolean;

function HasCommandLineParameter(const Expected: String): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), Expected) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ShowUninstallOptions(): Boolean;
var
  OptionsForm: TSetupForm;
  Explanation: TNewStaticText;
  DeleteCheckBox: TNewCheckBox;
  ContinueButton: TNewButton;
  CancelButton: TNewButton;
begin
  OptionsForm := CreateCustomForm(ScaleX(430), ScaleY(150), False, True);
  try
    OptionsForm.Caption := '卸载 SelectionAssistant';
    OptionsForm.Position := poScreenCenter;

    Explanation := TNewStaticText.Create(OptionsForm);
    Explanation.Parent := OptionsForm;
    Explanation.Left := ScaleX(16);
    Explanation.Top := ScaleY(16);
    Explanation.Width := ScaleX(398);
    Explanation.Height := ScaleY(36);
    Explanation.AutoSize := False;
    Explanation.WordWrap := True;
    Explanation.Caption := '应用文件将被删除。默认保留本地设置、历史、日志和模型凭据。';

    DeleteCheckBox := TNewCheckBox.Create(OptionsForm);
    DeleteCheckBox.Parent := OptionsForm;
    DeleteCheckBox.Left := ScaleX(16);
    DeleteCheckBox.Top := ScaleY(62);
    DeleteCheckBox.Width := ScaleX(398);
    DeleteCheckBox.Caption := '同时删除本地数据和 SelectionAssistant/ 模型凭据';
    DeleteCheckBox.Checked := False;

    ContinueButton := TNewButton.Create(OptionsForm);
    ContinueButton.Parent := OptionsForm;
    ContinueButton.Caption := '继续卸载';
    ContinueButton.ModalResult := mrOk;
    ContinueButton.Default := True;
    ContinueButton.Left := ScaleX(238);
    ContinueButton.Top := ScaleY(108);
    ContinueButton.Width := ScaleX(84);

    CancelButton := TNewButton.Create(OptionsForm);
    CancelButton.Parent := OptionsForm;
    CancelButton.Caption := '取消';
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;
    CancelButton.Left := ScaleX(330);
    CancelButton.Top := ScaleY(108);
    CancelButton.Width := ScaleX(84);

    Result := OptionsForm.ShowModal = mrOk;
    if Result then
      DeleteLocalData := DeleteCheckBox.Checked;
  finally
    OptionsForm.Free;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  DeleteLocalData := False;
  if UninstallSilent then
  begin
    DeleteLocalData := HasCommandLineParameter('/DELETELOCALDATA');
    Result := True;
  end
  else
    Result := ShowUninstallOptions;
end;

procedure RunAppCommand(const Parameters: String);
var
  ExecutablePath: String;
  ResultCode: Integer;
begin
  ExecutablePath := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(ExecutablePath) then
  begin
    if not Exec(
        ExecutablePath,
        Parameters,
        '',
        SW_HIDE,
        ewWaitUntilTerminated,
        ResultCode) then
      Log(Format('Unable to run application lifecycle command: %s', [Parameters]));
  end;
end;

procedure RequestRunningInstanceExit();
begin
  { Contract: this command returns only after the primary instance exits or times out. }
  RunAppCommand('--exit-running-instance');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  RequestRunningInstanceExit;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RequestRunningInstanceExit;
    if DeleteLocalData then
    begin
      { The application command delegates only to the prefix-guarded DeleteAllAsync. }
      RunAppCommand('--delete-provider-credentials');
      { This fixed current-user path is the only local data tree the uninstaller may remove. }
      if not DelTree(
          ExpandConstant('{localappdata}\SelectionAssistant'),
          True,
          True,
          True) then
        Log('Unable to remove all SelectionAssistant local data.');
    end;
  end;
end;

#ifndef LauncherFile
  #error Specify the launcher executable with /DLauncherFile
#endif
#ifndef ProductVersion
  #error Specify the launcher version with /DProductVersion
#endif
#ifndef FileVersion
  #error Specify the Windows file version with /DFileVersion
#endif

[Setup]
AppId={{DD0BE2D1-3F96-4E79-A332-B58A4B78363D}
AppName=Kristal Launcher
AppVersion={#ProductVersion}
AppPublisher=Jotabelike
AppPublisherURL=https://github.com/Jotabelike/kristal-launcher
AppUpdatesURL=https://github.com/Jotabelike/kristal-launcher/releases
VersionInfoVersion={#FileVersion}
VersionInfoProductName=Kristal Launcher
VersionInfoDescription=Kristal Launcher Setup
DefaultDirName={localappdata}\Programs\Kristal Launcher
DefaultGroupName=Kristal Launcher
PrivilegesRequired=lowest
DisableWelcomePage=yes
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableStartupPrompt=yes
RestartApplications=no
UninstallDisplayIcon={app}\Kristal Launcher.exe
SetupIconFile=..\assets\kristal.ico
WizardStyle=modern dark polar hidebevels includetitlebar
WizardSizePercent=110,100
WizardBackColor=#0B1629
WizardImageFile=..\assets\kristal.png
WizardSmallImageFile=..\assets\kristal.png
WizardImageBackColor=#0B1629
WizardSmallImageBackColor=#11253C
OutputBaseFilename=Kristal Launcher Setup
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=Kristal Launcher Setup
WizardSelectDir=Kristal Launcher
SelectDirDesc=Version {#ProductVersion}
SelectDirLabel3=Installation folder
FinishedHeadingLabel=Ready to launch
FinishedLabel=You can open Kristal Launcher from the Start menu.
FinishedLabelNoIcons=Kristal Launcher is ready to use.

[CustomMessages]
DesktopShortcut=Create a desktop shortcut

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked

[Files]
Source: "{#LauncherFile}"; DestDir: "{app}"; DestName: "Kristal Launcher.exe"; Flags: ignoreversion

[Icons]
Name: "{group}\Kristal Launcher"; Filename: "{app}\Kristal Launcher.exe"; WorkingDir: "{app}"; AppUserModelID: "KristalLauncher.Desktop"
Name: "{userdesktop}\Kristal Launcher"; Filename: "{app}\Kristal Launcher.exe"; WorkingDir: "{app}"; AppUserModelID: "KristalLauncher.Desktop"; Check: ShouldCreateDesktopShortcut

[Run]
Filename: "{app}\Kristal Launcher.exe"; WorkingDir: "{app}"; Description: "Open Kristal Launcher"; Flags: nowait postinstall skipifsilent unchecked

[Code]
var
  DesktopShortcut: TNewCheckBox;

procedure StyleHeader;
var
  HeaderHeight, ExtraHeight, TitleLeft, TitleWidth, LogoSize: Integer;
  Accent: TPanel;
begin
  HeaderHeight := ScaleY(90);
  ExtraHeight := HeaderHeight - WizardForm.MainPanel.Height;
  WizardForm.MainPanel.Height := HeaderHeight;
  WizardForm.InnerNotebook.Top := WizardForm.InnerNotebook.Top + ExtraHeight;
  WizardForm.InnerNotebook.Height := WizardForm.InnerNotebook.Height - ExtraHeight;

  LogoSize := ScaleX(58);
  TitleLeft := ScaleX(96);
  TitleWidth := WizardForm.MainPanel.ClientWidth - TitleLeft - ScaleX(20);
  WizardForm.WizardSmallBitmapImage.SetBounds(ScaleX(22), (HeaderHeight - LogoSize) div 2, LogoSize, LogoSize);
  WizardForm.PageNameLabel.Font.Size := 17;
  WizardForm.PageNameLabel.Font.Style := [fsBold];
  WizardForm.PageNameLabel.SetBounds(TitleLeft, ScaleY(17), TitleWidth, ScaleY(31));
  WizardForm.PageDescriptionLabel.Font.Size := 10;
  WizardForm.PageDescriptionLabel.SetBounds(TitleLeft, ScaleY(52), TitleWidth, ScaleY(29));

  if not HighContrastActive then
  begin
    WizardForm.MainPanel.StyleElements := [];
    WizardForm.MainPanel.ParentBackground := False;
    WizardForm.MainPanel.Color := $3C2511;
    Accent := TPanel.Create(WizardForm);
    Accent.Parent := WizardForm.MainPanel;
    Accent.BevelOuter := bvNone;
    Accent.ParentBackground := False;
    Accent.StyleElements := [];
    Accent.Color := $654822;
    Accent.SetBounds(0, HeaderHeight - ScaleY(1), WizardForm.MainPanel.ClientWidth, ScaleY(1));
  end;
end;

procedure InitializeWizard;
var
  LogoSize: Integer;
begin
  StyleHeader;
  WizardForm.SelectDirBitmapImage.Visible := False;
  WizardForm.SelectDirBrowseLabel.Visible := False;
  WizardForm.SelectDirLabel.Left := WizardForm.DirEdit.Left;
  WizardForm.SelectDirLabel.Width := WizardForm.DirEdit.Width;
  WizardForm.SelectDirLabel.Font.Style := [fsBold];
  WizardForm.DirEdit.Top := WizardForm.SelectDirLabel.Top + WizardForm.SelectDirLabel.Height + ScaleY(10);
  WizardForm.DirBrowseButton.Top := WizardForm.DirEdit.Top +
    (WizardForm.DirEdit.Height - WizardForm.DirBrowseButton.Height) div 2;

  DesktopShortcut := TNewCheckBox.Create(WizardForm);
  DesktopShortcut.Parent := WizardForm.SelectDirPage;
  DesktopShortcut.Caption := ExpandConstant('{cm:DesktopShortcut}');
  DesktopShortcut.SetBounds(WizardForm.DirEdit.Left, WizardForm.DirEdit.Top + WizardForm.DirEdit.Height + ScaleY(17),
    WizardForm.DirEdit.Width, ScaleY(24));
  DesktopShortcut.TabOrder := WizardForm.DirBrowseButton.TabOrder + 1;

  LogoSize := ScaleX(94);
  WizardForm.WizardBitmapImage2.SetBounds(
    WizardForm.WizardBitmapImage2.Left + (WizardForm.WizardBitmapImage2.Width - LogoSize) div 2,
    WizardForm.WizardBitmapImage2.Top + ScaleY(56),
    LogoSize, LogoSize);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then
  begin
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
    DesktopShortcut.Checked := WizardIsTaskSelected('desktopicon');
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := PageID = wpSelectTasks;
end;

function ShouldCreateDesktopShortcut: Boolean;
begin
  if WizardSilent then
    Result := WizardIsTaskSelected('desktopicon')
  else
    Result := DesktopShortcut.Checked;
end;

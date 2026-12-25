Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\YHMX.SpaceManager"
!define APP "Windows 空间管理器"
!define VERSION "1.2.0"
!define ICON "SpaceManager\Assets\App.ico"
!ifndef OUTPUT_EXE
 !define OUTPUT_EXE "dist\空间管理器-安装.exe"
!endif

Name "${APP}"
Caption "${APP}  ${VERSION}"
OutFile "${OUTPUT_EXE}"
InstallDir "$LOCALAPPDATA\Programs\YHMX.SpaceManager"
RequestExecutionLevel user
ManifestSupportedOS all
SetCompressor /SOLID zlib
SetOverwrite on
ShowInstDetails show
ShowUninstDetails show
BrandingText "YHMX  /  Windows 10 x64"
VIProductVersion "1.2.0.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP}"
VIAddVersionKey /LANG=2052 "CompanyName" "YHMX"
VIAddVersionKey /LANG=2052 "FileDescription" "Windows 空间管理器安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "YHMX"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "安装 Windows 空间管理器"
!define MUI_WELCOMEPAGE_TEXT "查看真实占用和本机预览，用合集跨盘分组，通过画板查找工程引用。$\r$\n$\r$\n本程序只为当前 Windows 用户安装，不需要管理员权限。首次启动直接选择磁盘，在本机扫描。使用统计只列出能识别的应用和游戏。$\r$\n$\r$\n升级前请退出旧版并备份数据目录。首次升级主库时会另存一份旧库副本。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\SpaceManager.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开空间管理器"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_TEXT "安装完成。可从「开始」菜单启动 Windows 空间管理器。$\r$\n$\r$\n首次打开可选择磁盘扫描。使用统计、文件问答和分类设置均可按需查看。"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "卸载程序只移除本次安装的程序文件和入口。标签、合集、关联记录、扫描索引和操作清单保留在本机。如已保存模型密钥，可在卸载前到设置中移除。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Var Previous
Var WasLink
Function .onInit
 SetShellVarContext current
 SetRegView 64
 ${IfNot} ${RunningX64}
  MessageBox MB_OK|MB_ICONSTOP "需要 64 位 Windows。" /SD IDOK
  SetErrorLevel 2
  Abort
 ${EndIf}
 ReadRegStr $0 HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
 IntCmp $0 19045 winOK tooOld winOK
 tooOld:
  MessageBox MB_OK|MB_ICONSTOP "此版本面向 Windows 10 22H2（系统版本 19045）及以上。" /SD IDOK
  SetErrorLevel 2
  Abort
 winOK:
 ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
 IntCmp $0 528040 netOK noNet netOK
 noNet:
  MessageBox MB_OK|MB_ICONSTOP "需要 .NET Framework 4.8 或更高版本。请先检查系统组件。" /SD IDOK
  SetErrorLevel 2
  Abort
 netOK:
 ReadRegStr $Previous HKCU "${KEY}" "InstallLocation"
 ${If} $Previous != ""
  IfFileExists "$Previous\SpaceManager.install.ini" 0 +2
   StrCpy $INSTDIR "$Previous"
 ${EndIf}
FunctionEnd

!macro NotRunning MSG
 IfFileExists "$INSTDIR\SpaceManager.exe" 0 noRunning
 System::Call 'kernel32::CreateFileW(w "$INSTDIR\SpaceManager.exe", i 0x40000000, i 0, p 0, i 3, i 0x80, p 0) p.r4'
 IntCmp $4 -1 stillRunning
 System::Call 'kernel32::CloseHandle(p r4)'
 Goto noRunning
 stillRunning:
  MessageBox MB_OK|MB_ICONSTOP "${MSG}" /SD IDOK
  SetErrorLevel 5
  Abort
 noRunning:
!macroend

Section "安装"
 SetShellVarContext current
 SetRegView 64
 StrCpy $WasLink "0"
 StrLen $0 "$INSTDIR"
 ${If} $0 < 4
 ${OrIf} $0 > 190
  Goto wrongFolder
 ${EndIf}
 ${If} $Previous != ""
 ${AndIf} $Previous != "$INSTDIR"
  IfFileExists "$Previous\SpaceManager.install.ini" wrongFolder 0
 ${EndIf}
 IfFileExists "$INSTDIR\portable.mode" wrongFolder 0
 IfFileExists "$INSTDIR\*.*" 0 fresh
 ReadINIStr $1 "$INSTDIR\SpaceManager.install.ini" "Installation" "Product"
 StrCmp $1 "YHMX.SpaceManager" 0 wrongFolder
 ReadINIStr $WasLink "$INSTDIR\SpaceManager.install.ini" "Installation" "Link"
 Goto fresh
 wrongFolder:
  MessageBox MB_OK|MB_ICONEXCLAMATION "请选择一个新的独立文件夹，或沿用原安装目录。请不要选磁盘根目录或便携版目录。" /SD IDOK
  SetErrorLevel 4
  Abort
 fresh:
 !insertmacro NotRunning "程序仍在运行或目录不可写。请从托盘彻底退出后重试。"
 ClearErrors
 SetOutPath "$INSTDIR"
 File "dist\payload\SpaceManager.exe"
 File "dist\payload\SpaceManager.exe.config"
 File "dist\payload\*.dll"
 File "dist\payload\使用说明.html"
 SetOutPath "$INSTDIR\ThirdParty"
 File "dist\payload\ThirdParty\*.txt"
 SetOutPath "$INSTDIR"
 WriteUninstaller "$INSTDIR\卸载空间管理器.exe"
 IfErrors writeFailed
 IfSilent noLink 0
 ${If} $WasLink == "1"
  Goto makeLink
 ${EndIf}
 IfFileExists "$SMPROGRAMS\Windows 空间管理器.lnk" noLink 0
 makeLink:
  CreateShortcut "$SMPROGRAMS\Windows 空间管理器.lnk" "$INSTDIR\SpaceManager.exe" "" "$INSTDIR\SpaceManager.exe" 0
  StrCpy $WasLink "1"
 noLink:
 WriteINIStr "$INSTDIR\SpaceManager.install.ini" "Installation" "Product" "YHMX.SpaceManager"
 WriteINIStr "$INSTDIR\SpaceManager.install.ini" "Installation" "Link" "$WasLink"
 WriteRegStr HKCU "${KEY}" "DisplayName" "${APP}"
 WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
 WriteRegStr HKCU "${KEY}" "Publisher" "YHMX"
 WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
 WriteRegStr HKCU "${KEY}" "DisplayIcon" '"$INSTDIR\SpaceManager.exe",0'
 WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\卸载空间管理器.exe"'
 WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\卸载空间管理器.exe" /S'
 WriteRegDWORD HKCU "${KEY}" "NoModify" 1
 WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
 IfErrors writeFailed
 SetErrorLevel 0
 Goto setupDone
 writeFailed:
  MessageBox MB_OK|MB_ICONSTOP "未能写入用户目录或卸载登记。请检查路径与权限。" /SD IDOK
  SetErrorLevel 6
  Abort
 setupDone:
SectionEnd

Section "Uninstall"
 SetShellVarContext current
 SetRegView 64
 ReadINIStr $1 "$INSTDIR\SpaceManager.install.ini" "Installation" "Product"
 ReadRegStr $2 HKCU "${KEY}" "InstallLocation"
 ${If} $1 != "YHMX.SpaceManager"
 ${OrIf} $2 != "$INSTDIR"
  MessageBox MB_OK|MB_ICONSTOP "当前目录与安装记录不符，未删除文件。" /SD IDOK
  SetErrorLevel 7
  Abort
 ${EndIf}
 !insertmacro NotRunning "请先退出运行中的 Windows 空间管理器，再卸载。"
 ReadINIStr $WasLink "$INSTDIR\SpaceManager.install.ini" "Installation" "Link"
 ${If} $WasLink == "1"
  Delete "$SMPROGRAMS\Windows 空间管理器.lnk"
 ${EndIf}
 Delete "$INSTDIR\SpaceManager.exe"
 Delete "$INSTDIR\SpaceManager.exe.config"
 Delete "$INSTDIR\Microsoft.Data.Sqlite.dll"
 Delete "$INSTDIR\SQLitePCLRaw.core.dll"
 Delete "$INSTDIR\SQLitePCLRaw.provider.e_sqlite3.dll"
 Delete "$INSTDIR\e_sqlite3.dll"
 Delete "$INSTDIR\System.Buffers.dll"
 Delete "$INSTDIR\System.Memory.dll"
 Delete "$INSTDIR\System.Numerics.Vectors.dll"
 Delete "$INSTDIR\System.Runtime.CompilerServices.Unsafe.dll"
 Delete "$INSTDIR\VirtualizingWrapPanel.dll"
 Delete "$INSTDIR\使用说明.html"
 Delete "$INSTDIR\ThirdParty\关于第三方组件.txt"
 Delete "$INSTDIR\ThirdParty\MIT-dotnet.txt"
 Delete "$INSTDIR\ThirdParty\NSIS.txt"
 Delete "$INSTDIR\ThirdParty\SQLite.txt"
 Delete "$INSTDIR\ThirdParty\Apache-2.0.txt"
 Delete "$INSTDIR\ThirdParty\VirtualizingWrapPanel-MIT.txt"
 RMDir "$INSTDIR\ThirdParty"
 DeleteRegKey HKCU "${KEY}"
 Delete "$INSTDIR\SpaceManager.install.ini"
 Delete "$INSTDIR\卸载空间管理器.exe"
 RMDir "$INSTDIR"
 SetErrorLevel 0
SectionEnd

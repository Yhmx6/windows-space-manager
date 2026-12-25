param(
    [Parameter(Mandatory=$true)][string]$MakeNSIS,
    [Parameter(Mandatory=$true)][string]$Baseline,
    [switch]$FreshOnly,
    [switch]$StartPortable
)
# 仅用在自己的构建目录。两版测试程序保留原安装逻辑，替换登记名称和默认目录，绝不运行正式安装包。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$src=Split-Path -Parent $PSScriptRoot
$old=(Resolve-Path -LiteralPath $Baseline).Path
$identity=[guid]::NewGuid().ToString('N')
$base=Join-Path $src ('dist\package-check-'+$identity)
if(Test-Path -LiteralPath $base){throw '不复用已有路径。'}
$null=New-Item -ItemType Directory -Path $base
$work=(Resolve-Path -LiteralPath $base).Path
if(!$work.StartsWith((Join-Path $src 'dist\package-check-')) -or (Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint){throw '路径无效'}
$target=Join-Path $work 'Installed'
$reg='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\YHMX.SpaceManager'
$testReg=$reg+'.Test.'+$identity
if((Test-Path -LiteralPath $testReg) -or (Test-Path -LiteralPath $target)){throw '不覆盖已有实例。'}
function Read-Registration {
    if(!(Test-Path -LiteralPath $reg)){return 'absent'}
    $info=Get-ItemProperty -LiteralPath $reg
    return ($info.DisplayVersion+'|'+$info.InstallLocation+'|'+$info.UninstallString)
}
$prior=Read-Registration
function Confirm-Contents([string]$Payload,[string]$To){
    $payloadRoot=(Resolve-Path -LiteralPath $Payload).Path
    $files=Get-ChildItem -LiteralPath $payloadRoot -Recurse -File
    if($files.Count -ne 18){throw '分发文件数量异常。'}
    foreach($f in $files){
        $rel=[IO.Path]::GetRelativePath($payloadRoot,$f.FullName)
        if($rel -match '(^Data[\\/]|\.(db|cred|pdb|log|sqlite)$)'){throw '含非分发内容。'}
        if((Get-FileHash -LiteralPath $f.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $To $rel)).Hash){throw "校验失败 $rel"}
    }
    "18 个程序及第三方许可文件逐一核对一致"
}
function Install-Fixture([string]$Source,[string]$Version){
    $stage=Join-Path $work $Version
    $null=New-Item -ItemType Directory -Path (Join-Path $stage 'dist')
    $null=New-Item -ItemType Directory -Path (Join-Path $stage 'SpaceManager\Assets')
    Copy-Item -LiteralPath (Join-Path $Source 'dist\payload') -Destination (Join-Path $stage 'dist') -Recurse
    Copy-Item -LiteralPath (Join-Path $Source 'SpaceManager\Assets\App.ico') -Destination (Join-Path $stage 'SpaceManager\Assets')
    $script=Get-Content -LiteralPath (Join-Path $Source 'Installer.nsi') -Raw -Encoding utf8
    $tag='Uninstall\YHMX.SpaceManager"'
    $script=$script.Replace($tag,('Uninstall\YHMX.SpaceManager.Test.'+$identity+'"'))
    $script=$script.Replace('InstallDir "$LOCALAPPDATA\Programs\YHMX.SpaceManager"',('InstallDir "'+$target+'"'))
    if($script.Contains($tag) -or !$script.Contains("YHMX.SpaceManager.Test.$identity") -or !$script.Contains(('InstallDir "'+$target+'"'))){throw '测试安装范围检查失败。'}
    $script=$script.Replace('$SMPROGRAMS\Windows 空间管理器.lnk',('$INSTDIR\QA-'+$identity+'.lnk'))
    if ($script.Contains('$SMPROGRAMS\Windows 空间管理器.lnk')) { throw '测试快捷方式未隔离' }
    Set-Content -LiteralPath (Join-Path $stage 'Installer.nsi') -Value $script -Encoding utf8
    Push-Location $stage
    try {
        & $MakeNSIS /INPUTCHARSET UTF8 /V1 /DOUTPUT_EXE=isolated.exe Installer.nsi
        if($LASTEXITCODE -ne 0){throw '无法生成独立安装样本'}
        $p=Start-Process -FilePath (Join-Path $stage 'isolated.exe') -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
        if($p.ExitCode -ne 0){throw "安装样本执行失败 $($p.ExitCode)"}
    }finally{Pop-Location}
    $registration=Get-ItemProperty -LiteralPath $testReg
    if($registration.InstallLocation -ne $target -or $registration.DisplayVersion -ne $Version){throw '安装登记不匹配'}
    if((Read-Registration) -ne $prior){throw '正式登记发生变化。'}
    "隔离安装 $Version 成功"
    Confirm-Contents (Join-Path $Source 'dist\payload') $target
}
$oldVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $old 'dist\payload\SpaceManager.exe')).ProductVersion
if($oldVersion -notmatch '^(0\.2\.1|0\.3\.0|0\.3\.1|0\.3\.2|0\.4\.0|0\.4\.1|0\.5\.0|0\.5\.1|0\.8\.5|1\.0\.0|1\.1\.0)(?:\.0)?(?:\+.*)?$'){throw '仅支持独立的旧版验证目录。'}
$baseVersion=$Matches[1]
$extra=Join-Path $target '保留样本.txt'
if($FreshOnly){
    '全新安装验证'
    Install-Fixture $src '1.2.0'
    Set-Content -LiteralPath $extra -Encoding utf8 -Value $identity
}else{
    Install-Fixture $old $baseVersion
    Set-Content -LiteralPath $extra -Encoding utf8 -Value $identity
    Install-Fixture $src '1.2.0'
}
if((Get-Content -LiteralPath $extra -Raw).Trim() -ne $identity){throw '升级遗漏用户样本。'}
$uninstaller=Join-Path $target '卸载空间管理器.exe'
if((Resolve-Path -LiteralPath $target).Path -ne $target -or !(Test-Path -LiteralPath $uninstaller) -or
   (Get-ItemProperty -LiteralPath $testReg).InstallLocation -ne $target){throw '拒绝操作非测试目标'}
$p=Start-Process -FilePath $uninstaller -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
if($p.ExitCode -ne 0 -or (Test-Path -LiteralPath $testReg) -or (Test-Path -LiteralPath (Join-Path $target 'SpaceManager.exe'))){throw '隔离卸载失败'}
if((Read-Registration) -ne $prior -or (Get-Content -LiteralPath $extra -Raw).Trim() -ne $identity){throw '正式登记或独立样本不一致'}
"隔离卸载通过，额外样本保留，原有安装登记未变"
$portable=Join-Path $work 'Portable'
$archive=Join-Path $src 'dist\SpaceManager-1.2.0-win10-x64-portable.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$portable,[Text.Encoding]::UTF8)
if(!(Test-Path -LiteralPath (Join-Path $portable 'portable.mode')) -or @(Get-ChildItem -LiteralPath $portable -File -Recurse).Count -ne 19){throw '便携版清单异常'}
Confirm-Contents (Join-Path $src 'dist\payload') $portable
if($StartPortable) {
    if($baseVersion -ne '0.2.1'){throw '启动迁移检查需指定 v0.2.1 基线及其测试库。'}
    if(Get-Process -Name 'SpaceManager' -ErrorAction SilentlyContinue){throw '有其他实例运行，跳过启动。'}
    $exe=Join-Path $portable 'SpaceManager.exe'
    $data=Join-Path $portable 'Data'
    $fixture=@(Get-ChildItem -Path (Join-Path $old 'dist\verification\qa-samples\*\数据库\space.db') -File -ErrorAction SilentlyContinue | Select-Object -First 1)
    if(!$fixture.Count){$fixture=@(Get-ChildItem -Path (Join-Path $old 'dist\qa-samples\*\数据库\space.db') -File -ErrorAction SilentlyContinue | Select-Object -First 1)}
    if(!$fixture.Count){throw '需要 v0.2.1 基线测试生成的隔离数据库'}
    $null=New-Item -ItemType Directory -Path $data
    Copy-Item -LiteralPath $fixture[0].FullName -Destination (Join-Path $data 'space.db')
    foreach($n in 1,2) {
        $p=Start-Process -FilePath $exe -WorkingDirectory $portable -ArgumentList '--minimized' -WindowStyle Hidden -PassThru
        try{
            if(!$p.WaitForInputIdle(20000)){throw '启动未响应'}
            Start-Sleep -Milliseconds 1100
            $p.Refresh()
            if($p.HasExited -or $p.MainWindowHandle -eq 0 -or $p.Path -ne $exe){throw '便携版未到达预期窗口'}
            if(!$p.CloseMainWindow() -or !$p.WaitForExit(15000) -or $p.ExitCode -ne 0){throw '测试启动后未正常关闭'}
        }finally{
            $p.Refresh()
            if(!$p.HasExited -and $p.Path -eq $exe){$p | Stop-Process}
        }
        "便携版第 $n 次启动及正常退出通过"
    }
    if(@(Get-ChildItem -LiteralPath $data -Filter 'before-v4-*.db' -File).Count -ne 1){throw '升级备份没有恰好生成一次'}
    "从真实 v0.2.1 程序生成的测试库迁移，备份计数为 1"
}
"验证目录 $work"

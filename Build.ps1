param(
  [string]$DotNet="dotnet",
  [string]$MakeNSIS="makensis.exe",
  [switch]$SkipTests,
  [switch]$PortableOnly,
  [switch]$NoRestore
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
Push-Location -LiteralPath $PSScriptRoot
try {
 $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
 $env:DOTNET_NOLOGO='1'
 & (Join-Path $PSScriptRoot 'Docs\MakeGuide.ps1')
 if(-not $NoRestore){
   & $DotNet restore 'Tests\Tests.csproj' --configfile 'NuGet.Config' --locked-mode
   if($LASTEXITCODE -ne 0){throw 'NuGet restore failed'}
 }
 # WPF 增量构建可能沿用上一轮的 GeneratedInternalTypeHelper，发布时强制两遍标记编译。
 & $DotNet build 'Tests\Tests.csproj' --no-restore --no-incremental -c Release --nologo -v minimal
 if($LASTEXITCODE -ne 0){throw 'Release build failed'}
 $bin=Join-Path $PSScriptRoot 'SpaceManager\bin\x64\Release\net48'
 $out=Join-Path $PSScriptRoot 'dist'
 $payload=Join-Path $out 'payload'
 $stage=Join-Path $out 'portable'
 foreach($path in @($out,$payload,$stage)){
   if(-not(Test-Path -LiteralPath $path)){New-Item -ItemType Directory -Path $path|Out-Null}
   $item=Get-Item -LiteralPath $path -Force
   if(($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Output cannot be a junction'}
 }
 if(-not $SkipTests){
   Push-Location -LiteralPath $out
   try{
     & (Join-Path $PSScriptRoot 'Tests\bin\x64\Release\net48\SpaceManager.Tests.exe') base catalog usage recorder tree index refresh ownership ai-mock deepseek products libraries capacity verified-data cleanup-safety system-history
     if($LASTEXITCODE -ne 0){throw 'Tests failed'}
   }finally{Pop-Location}
 }
 $program=[IO.File]::ReadAllBytes((Join-Path $bin 'SpaceManager.exe'))
 if([Text.Encoding]::UTF8.GetString($program).Contains('SpaceManager.pdb')){throw 'Release contains a debug path'}
 $files=@('SpaceManager.exe','SpaceManager.exe.config','Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll','e_sqlite3.dll','System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll','VirtualizingWrapPanel.dll')
 $notices=@('关于第三方组件.txt','Apache-2.0.txt','MIT-dotnet.txt','NSIS.txt','SQLite.txt','VirtualizingWrapPanel-MIT.txt')
 foreach($folder in @($payload,$stage)){
   foreach($name in $files){Copy-Item -LiteralPath (Join-Path $bin $name) -Destination $folder -Force}
   Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.html') -Destination $folder -Force
   $third=Join-Path $folder 'ThirdParty'
   if(-not(Test-Path -LiteralPath $third)){New-Item -ItemType Directory -Path $third|Out-Null}
   foreach($n in $notices){Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('ThirdParty\'+$n)) -Destination $third -Force}
   if(@(Get-ChildItem -LiteralPath $third -File -Force).Count -ne $notices.Count){throw 'Unexpected notice files'}
   $unknown=@(Get-ChildItem -LiteralPath $folder -Force | Where-Object {$_.Name -notin $files -and $_.Name -notin @('ThirdParty','使用说明.html','portable.mode')})
   if($unknown.Count -gt 0){throw 'Unexpected output files. Build into clean dist, never into a personal data folder.'}
 }
 Set-Content -LiteralPath (Join-Path $stage 'portable.mode') -Encoding ASCII -Value 'SpaceManager Portable 1.2.0'
 $archive=Join-Path $out 'SpaceManager-1.2.0-win10-x64-portable.zip'
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 if(Test-Path -LiteralPath $archive){Remove-Item -LiteralPath $archive -Force}
 [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$archive,[System.IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
 if(-not $PortableOnly){
    & $MakeNSIS '/INPUTCHARSET' 'UTF8' '/OUTPUTCHARSET' 'UTF8' '/V3' '/DOUTPUT_EXE=dist\SpaceManager-1.2.0-win10-x64-setup.exe' 'Installer.nsi'
    if($LASTEXITCODE -ne 0){throw 'NSIS failed'}
 }
 Get-ChildItem -LiteralPath $out -File | Select-Object Name,Length
}finally{Pop-Location}

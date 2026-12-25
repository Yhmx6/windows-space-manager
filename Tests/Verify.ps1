param(
  [string]$DotNet = "dotnet",
  [switch]$UseBuiltArtifacts,
  [switch]$IncludeUserCatalog,
  [switch]$IncludeWholeScan,
  [switch]$IncludeShell,
  [switch]$IncludeNuGet,
  [string]$SecondDrive = "",
  [switch]$IncludeScale,
  [switch]$IncludeSoak,
  [switch]$IncludeUI,
  [switch]$ContinueOnFailure
)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$root=Split-Path -Parent $PSScriptRoot
$runner=Join-Path $PSScriptRoot 'bin\x64\Release\net48\SpaceManager.Tests.exe'
$stage=Join-Path $root 'dist\verification'
if(-not (Test-Path -LiteralPath $stage)){New-Item -ItemType Directory -Path $stage|Out-Null}
if((Get-Item -LiteralPath $stage).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Use a fresh, regular test directory.'}
$oldDrive=$env:WSM_TEST_VOLUME
$oldRoot=$env:DOTNET_ROOT
$failures=[System.Collections.Generic.List[string]]::new()
function Invoke-VerifiedCase {
 param([string[]]$CaseNames)
 "SUITE "+($CaseNames -join ' ')
 & $runner @CaseNames
 if($LASTEXITCODE -ne 0){
    $failures.Add(($CaseNames -join ' '))
    if(!$ContinueOnFailure){throw ('Failed: '+($CaseNames -join ' '))}
 }
}
try {
 if(-not $UseBuiltArtifacts) {
    & $DotNet restore (Join-Path $PSScriptRoot 'Tests.csproj') --configfile (Join-Path $root 'NuGet.Config') --locked-mode
    if($LASTEXITCODE -ne 0){throw 'Restore failed.'}
    & $DotNet build (Join-Path $PSScriptRoot 'Tests.csproj') --no-restore -c Release
    if($LASTEXITCODE -ne 0){throw 'Build failed.'}
 }
 if($SecondDrive){
    if($SecondDrive -notmatch '^[a-zA-Z]:?$'){throw 'Pass a drive letter for SecondDrive.'}
    $env:WSM_TEST_VOLUME=$SecondDrive.Substring(0,1).ToUpperInvariant()
 }
 Push-Location -LiteralPath $stage
 try {
   Invoke-VerifiedCase -CaseNames @('base','catalog','usage','recorder','tree')
   Invoke-VerifiedCase -CaseNames @('volumes','index','refresh','ownership','ai-mock','deepseek','products','libraries')
   Invoke-VerifiedCase -CaseNames @('system-history')
   Invoke-VerifiedCase -CaseNames @('ledger')
   Invoke-VerifiedCase -CaseNames @('projects-v1')
   Invoke-VerifiedCase -CaseNames @('capacity')
   Invoke-VerifiedCase -CaseNames @('system-space')
   Invoke-VerifiedCase -CaseNames @('verified-data')
   Invoke-VerifiedCase -CaseNames @('cleanup-safety')
   if($IncludeScale){
      Invoke-VerifiedCase -CaseNames @('native-sample')
      Invoke-VerifiedCase -CaseNames @('index-scale')
   }
   if($IncludeSoak){Invoke-VerifiedCase -CaseNames @('ui-soak')}
   if($SecondDrive){Invoke-VerifiedCase -CaseNames @('cross-index')}
   if($IncludeUserCatalog){
      Invoke-VerifiedCase -CaseNames @('discover','measure','uri')
   }
   if($IncludeWholeScan){Invoke-VerifiedCase -CaseNames @('full-readonly')}
   if($IncludeNuGet){
      $env:DOTNET_ROOT=Split-Path -Parent (Get-Command -Name $DotNet -CommandType Application|Select-Object -First 1).Source
      Invoke-VerifiedCase -CaseNames @('nuget-rebuild')
   }
   if($PSVersionTable.PSVersion.Major -ge 7){
      & (Join-Path $PSScriptRoot 'Junction.ps1') -TestExe $runner
   }
   if($IncludeUI){
      Invoke-VerifiedCase -CaseNames @('previews')
      Invoke-VerifiedCase -CaseNames @('move-ui')
      Invoke-VerifiedCase -CaseNames @('object-ui')
      Invoke-VerifiedCase -CaseNames @('density')
      Invoke-VerifiedCase -CaseNames @('expanded')
      Invoke-VerifiedCase -CaseNames @('map')
      Invoke-VerifiedCase -CaseNames @('desktop')
      Invoke-VerifiedCase -CaseNames @('workspace-bounds')
      Invoke-VerifiedCase -CaseNames @('simple')
      Invoke-VerifiedCase -CaseNames @('explorer')
      Invoke-VerifiedCase -CaseNames @('questions')
      Invoke-VerifiedCase -CaseNames @('insights')
      Invoke-VerifiedCase -CaseNames @('filecommands')
      Invoke-VerifiedCase -CaseNames @('navigation')
      Invoke-VerifiedCase -CaseNames @('index-ui')
      Invoke-VerifiedCase -CaseNames @('welcome')
      Invoke-VerifiedCase -CaseNames @('artwork')
      Invoke-VerifiedCase -CaseNames @('index-flow')
      Invoke-VerifiedCase -CaseNames @('refresh-boundaries')
      Invoke-VerifiedCase -CaseNames @('rendered-artwork')
      Invoke-VerifiedCase -CaseNames @('history-ui')
      Invoke-VerifiedCase -CaseNames @('identity-ui')
      Invoke-VerifiedCase -CaseNames @('icon-review')
      if($IncludeSoak){Invoke-VerifiedCase -CaseNames @('sustained-watch')}
      Invoke-VerifiedCase -CaseNames @('refresh-benchmark')
      Invoke-VerifiedCase -CaseNames @('gallery')
      Invoke-VerifiedCase -CaseNames @('showcase')
      Invoke-VerifiedCase -CaseNames @('acceptance')
      Invoke-VerifiedCase -CaseNames @('motion')
      if($SecondDrive){Invoke-VerifiedCase -CaseNames @('ui','twovol')}
      else {Invoke-VerifiedCase -CaseNames @('ui')}
   }
   if($IncludeShell){
      Invoke-VerifiedCase -CaseNames @('cache-flow')
      Invoke-VerifiedCase -CaseNames @('cache-return')
      if($SecondDrive){Invoke-VerifiedCase -CaseNames @('ops','twovol','bin')}
      else {Invoke-VerifiedCase -CaseNames @('ops','bin')}
   }
   if($SecondDrive){
      Invoke-VerifiedCase -CaseNames @('interrupt','stress')
      Invoke-VerifiedCase -CaseNames @('migration')
      $thirdVolume = [IO.Path]::GetPathRoot([IO.Path]::GetTempPath())
      if($thirdVolume -ne [IO.Path]::GetPathRoot($stage) -and $thirdVolume.Substring(0,1) -ne $env:WSM_TEST_VOLUME){
          Invoke-VerifiedCase -CaseNames @('collections')
          Invoke-VerifiedCase -CaseNames @('relations')
          if($IncludeUI){
              Invoke-VerifiedCase -CaseNames @('collection-ui')
              Invoke-VerifiedCase -CaseNames @('board')
              Invoke-VerifiedCase -CaseNames @('platforms')
          }
      }else{ Write-Warning '三卷测试需要独立的临时卷和两个不同的固定 NTFS 卷。' }
      if($IncludeUI -and $IncludeShell){
          Invoke-VerifiedCase -CaseNames @('end-to-end')
          Invoke-VerifiedCase -CaseNames @('cross-flow')
          Invoke-VerifiedCase -CaseNames @('map-move')
      }
   }
 if($failures.Count){throw ("失败批次 "+($failures -join " | "))}
 }finally{Pop-Location}
}finally{
 $env:WSM_TEST_VOLUME=$oldDrive
 $env:DOTNET_ROOT=$oldRoot
}

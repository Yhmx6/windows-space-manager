param(
    [Parameter(Mandatory=$true)][string]$DotNet,
    [Parameter(Mandatory=$true)][string]$Baseline,
    [int]$Rounds=4
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
if($Rounds -lt 2 -or $Rounds -gt 16){throw '请指定 2 至 16 轮'}
$src=Split-Path -Parent $PSScriptRoot
$id=[guid]::NewGuid().ToString('N')
$lab=Join-Path $src ("dist\qa-samples\空间 测试 "+$id)
if(Test-Path -LiteralPath $lab){throw '不允许覆盖既有位置'}
foreach($dir in @('dist','dist\qa-samples')){
    $d=Join-Path $src $dir
    if(!(Test-Path -LiteralPath $d)){New-Item -ItemType Directory -Path $d|Out-Null}
    if((Get-Item -LiteralPath $d -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw '拒绝输出到联接'}
}
$null=New-Item -ItemType Directory -Path $lab
[IO.File]::WriteAllText((Join-Path $lab 'fixture.id'),$id)
$sdk=Split-Path -Parent (Resolve-Path -LiteralPath $DotNet).Path
$compiler=Join-Path $sdk 'sdk\8.0.428\Roslyn\bincore\csc.dll'
$nuget=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget\packages'}
$refs=Join-Path $nuget 'microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8'
$archive=Join-Path $src 'dist\SpaceManager-1.2.0-win10-x64-portable.zip'
$current=Join-Path $lab 'current'
$previous=Join-Path $lab 'previous'
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$current,[Text.Encoding]::UTF8)
if((Test-Path -LiteralPath "$current\Data") -or !(Test-Path -LiteralPath "$current\portable.mode")){throw '便携包状态不符'}
if((Get-FileHash -LiteralPath "$current\SpaceManager.exe").Hash -ne (Get-FileHash -LiteralPath "$src\dist\payload\SpaceManager.exe").Hash){throw '主程序不符'}
if([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Baseline 'SpaceManager.exe')).ProductVersion -ne '1.1.0'){throw '旧版必须为 v1.1.0 构建目录'}
$null=New-Item -ItemType Directory -Path $previous
foreach($file in Get-ChildItem -LiteralPath $current -File){
    if($file.Extension -notin '.exe','.config','.dll'){continue}
    Copy-Item -LiteralPath (Join-Path $Baseline $file.Name) -Destination $previous
}
function New-WindowCheck([string]$place){
    $exe=Join-Path $place 'SpaceManager.Evaluation.exe'
    Copy-Item -LiteralPath (Join-Path $place 'SpaceManager.exe.config') -Destination ($exe+'.config')
    $compilerArgs=@('-nologo','-noconfig','-nostdlib','-target:exe','-platform:x64','-langversion:12','-codepage:65001',"-out:$exe","-r:$place\SpaceManager.exe","-win32manifest:$src\SpaceManager\app.manifest")
    foreach($ref in @('mscorlib','System','System.Core','System.Web.Extensions','System.Data','System.Xaml','System.Windows.Forms','WindowsBase','PresentationFramework','PresentationCore')){
        $compilerArgs+=("-r:"+(Join-Path $refs ($ref+'.dll')))
    }
    & $DotNet $compiler @compilerArgs (Join-Path $PSScriptRoot 'PairedProbe.txt')
    if($LASTEXITCODE){throw '核对程序编译失败'}
}
function Invoke-WindowCheck([string]$label,[string]$action,[int]$n){
    & (Join-Path $lab "$label\SpaceManager.Evaluation.exe") $action $id $n
    if($LASTEXITCODE){throw "核对未通过 $label $action $n"}
}
New-WindowCheck $current
New-WindowCheck $previous
Push-Location -LiteralPath $lab
try{
    '在隔离进程加载便携包的生产主窗口和真实空库，不经过用户级单实例入口。'
    foreach($i in 1..3){Invoke-WindowCheck current window $i}
    Invoke-WindowCheck current seed 0
    foreach($i in 0..$Rounds){
        $order=if($i%2){@('current','previous')}else{@('previous','current')}
        foreach($version in $order){Invoke-WindowCheck $version run $i}
    }
}finally{Pop-Location}

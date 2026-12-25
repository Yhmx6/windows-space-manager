param(
    [Parameter(Mandatory=$true)][string]$DotNet,
    [Parameter(Mandatory=$true)][string]$SevenZip,
    [string]$OutFolder=''
)
# 普通用户运行，仅解开正式安装文件，不运行安装程序。所有重建写入全新独立目录。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$src=Split-Path -Parent $PSScriptRoot
$dist=Join-Path $src 'dist'
$payload=Join-Path $dist 'payload'
$version=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload 'SpaceManager.exe')).ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$'){throw '请先在源码根目录完成正式构建'}
$stage=if($OutFolder){[IO.Path]::GetFullPath($OutFolder)}else{Join-Path $dist ('rebuild-'+[Guid]::NewGuid().ToString('N'))}
if(Test-Path -LiteralPath $stage){throw '需要一个新的重建目录。'}
New-Item -ItemType Directory -Path $stage|Out-Null
$archive=Join-Path $stage ("Windows空间管理器-"+$version+"-源码.zip")
& (Join-Path $src 'PackageSource.ps1') -Destination $archive
$clean=Join-Path $stage 'from-source'
$portable=Join-Path $stage 'portable'
$installer=Join-Path $stage 'setup'
$prefix=Join-Path $dist ("SpaceManager-"+$version+"-win10-x64-")
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$clean,[Text.Encoding]::UTF8)
[IO.Compression.ZipFile]::ExtractToDirectory(($prefix+'portable.zip'),$portable,[Text.Encoding]::UTF8)
& $SevenZip x -y -bd -sccUTF-8 ('-o'+$installer) ($prefix+'setup.exe') | Out-Null
if($LASTEXITCODE -ne 0){throw '无法提取安装程序'}
if(!(Test-Path -LiteralPath (Join-Path $portable 'portable.mode')) -or @(Get-ChildItem $portable -File -Recurse -Force).Count -ne 19){throw '便携标记或清单异常'}
if(Test-Path -LiteralPath (Join-Path $installer 'portable.mode')){throw '安装程序含便携标记'}
$log=Join-Path $stage 'clean-build.log'
& (Join-Path $clean 'Build.ps1') -DotNet $DotNet -PortableOnly 2>&1 | Tee-Object -FilePath $log | Where-Object {$_ -match '^PASS=|FAIL |个警告|个错误'}
if($LASTEXITCODE){throw '交付源码重建没有完成。'}
$rebuilt=Join-Path $clean 'dist\payload'
$items=Get-ChildItem -LiteralPath $payload -Recurse -File -Force
if (@($items).Count -ne 18 -or @(Get-ChildItem -LiteralPath $rebuilt -File -Recurse -Force).Count -ne 18){throw '程序文件数量异常'}
$checks=foreach($f in ($items|Sort-Object FullName)){
    $rel=[IO.Path]::GetRelativePath($payload,$f.FullName)
    $sha=(Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    foreach($location in @($portable,$installer,$rebuilt)){
        if ((Get-FileHash -LiteralPath (Join-Path $location $rel)).Hash -ne $sha){throw "四方校验失败 $rel"}
    }
    "$sha  $($rel.Replace('\','/'))"
}
foreach($folder in @($portable,$installer,$payload,$rebuilt)){
    $unexpected=@(Get-ChildItem -LiteralPath $folder -Recurse -Force | Where-Object {
        $_.FullName -match '\\Data(?:\\|$)|\.(?:db|cred|sqlite|log|pdb|json|ps1|cs|lnk)$' -or $_.Attributes -band [IO.FileAttributes]::ReparsePoint})
    if($unexpected.Count){throw '发现数据、调试文件或链接'}
}
$checks|Set-Content -LiteralPath (Join-Path $stage '程序文件SHA256.txt') -Encoding utf8
"版本 $version，正式输出 / 便携包 / 安装包 / 源码重建的 18 个程序与许可文件 SHA-256 全部一致。"
"主程序 "+(Get-FileHash -LiteralPath (Join-Path $payload 'SpaceManager.exe')).Hash
"源码包 "+(Get-FileHash -LiteralPath $archive).Hash
"安装包 "+(Get-FileHash -LiteralPath ($prefix+'setup.exe')).Hash
"便携包 "+(Get-FileHash -LiteralPath ($prefix+'portable.zip')).Hash
"校验目录 $stage"

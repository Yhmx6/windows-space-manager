param([string]$TestExe)
$ErrorActionPreference='Stop'
$base=(Get-Location).ProviderPath
$id=[Guid]::NewGuid().ToString("N")
$dir=Join-Path $base ("junction-"+$id)
if(Test-Path -LiteralPath $dir){throw 'Unexpected directory'}
New-Item -ItemType Directory -Path $dir|Out-Null
$env:WSM_QA_JUNCTION=$dir
[IO.File]::WriteAllBytes((Join-Path $dir 'only.bin'),[byte[]]::new(8192))
$junction=Join-Path $dir 'loopback'
$redirect=Join-Path $dir 'User Data\Default\Cache'
$outside=Join-Path $base ('junction-proof-'+$id)
if(Test-Path -LiteralPath $outside){throw '不复用已有链接样本'}
$null=New-Item -ItemType Directory -Path (Split-Path -Parent $redirect)
$null=New-Item -ItemType Directory -Path (Join-Path $outside 'Cache_Data')
$marker=Join-Path $outside 'Cache_Data\protected.bin'
[IO.File]::WriteAllBytes($marker,[byte[]]::new(4096))
$initial=(Get-FileHash -LiteralPath $marker).Hash
try{
    New-Item -ItemType Junction -Path $junction -Target $dir|Out-Null
    New-Item -ItemType Junction -Path $redirect -Target $outside|Out-Null
    & $TestExe junction
    if($LASTEXITCODE -ne 0){throw 'Junction test failed'}
}finally{
    $hold=Get-Item -LiteralPath $redirect -Force -ErrorAction SilentlyContinue
    if($null -ne $hold -and $hold.LinkType -eq 'Junction' -and $hold.FullName -eq $redirect -and $hold.Target -eq $outside -and $hold.FullName.StartsWith($base+'\junction-'+$id+'\')){
        Remove-Item -LiteralPath $redirect -Force
    }
    if((Get-FileHash -LiteralPath $marker).Hash -ne $initial){throw '隔离联接指向的样本发生变化'}
    $link=Get-Item -LiteralPath $junction -Force -ErrorAction SilentlyContinue
    if($null -ne $link -and $link.LinkType -eq 'Junction' -and $link.FullName -eq $junction -and $link.Target -eq $dir -and $link.FullName.StartsWith($base+'\junction-'+$id+'\')){
        Remove-Item -LiteralPath $junction -Force
    }
    $env:WSM_QA_JUNCTION=$null
    if(-not(Test-Path -LiteralPath (Join-Path $dir 'only.bin'))){throw 'Sample missing'}
}

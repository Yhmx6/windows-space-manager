param([int]$Runs=3)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$src=Split-Path -Parent $PSScriptRoot
if($Runs -lt 1 -or $Runs -gt 15){throw '启动轮数无效'}
if(Get-Process -Name SpaceManager -ErrorAction SilentlyContinue){throw '已有空间管理器在运行，不向现有实例发送激活信号。'}
$folder=Join-Path $src ('dist\launch-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $folder){throw '测试目录必须全新'}
$archive=Join-Path $src 'dist\SpaceManager-1.2.0-win10-x64-portable.zip'
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$folder,[Text.Encoding]::UTF8)
$exe=Join-Path $folder 'SpaceManager.exe'
if(!(Test-Path -LiteralPath (Join-Path $folder 'portable.mode')) -or
   (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath (Join-Path $src 'dist\payload\SpaceManager.exe')).Hash){throw '便携模式或主程序不符'}
$data=Join-Path $folder 'Data'
if(Test-Path -LiteralPath $data){throw '便携包预置了数据'}
foreach($n in (1..$Runs)){
    if(Get-Process -Name SpaceManager -ErrorAction SilentlyContinue){throw '检测到其他实例，停止测试。'}
    $time=[Diagnostics.Stopwatch]::StartNew()
    $p=Start-Process -FilePath $exe -WorkingDirectory $folder -ArgumentList '--minimized' -WindowStyle Hidden -PassThru
    try{
        if(!$p.WaitForInputIdle(25000)){throw '启动未响应'}
        $p.Refresh()
        while($time.ElapsedMilliseconds -lt 24000 -and !$p.HasExited -and ($p.MainWindowHandle -eq 0 -or !(Test-Path -LiteralPath (Join-Path $data 'space.db')))){
            Start-Sleep -Milliseconds 80
            $p.Refresh()
        }
        $startup=$time.ElapsedMilliseconds
        if($p.HasExited -or $p.MainWindowHandle -eq 0 -or $p.Path -ne $exe){throw '启动未正常完成'}
        Start-Sleep -Milliseconds 1100
        $p.Refresh()
        $memory=[Math]::Round($p.WorkingSet64/1MB,1)
        $time.Restart()
        if(!$p.CloseMainWindow() -or !$p.WaitForExit(20000) -or $p.ExitCode -ne 0){throw '测试启动后未正常关闭'}
        "OK 便携启动 $n，窗口和本机空库就绪 $startup ms，工作集 $memory MiB，正常关闭 $($time.ElapsedMilliseconds) ms"
    }finally{$p.Dispose()}
}
if(!(Test-Path -LiteralPath (Join-Path $data 'space.db')) -or (Test-Path -LiteralPath (Join-Path $data 'index.db'))){throw '未主动选盘时初始化行为不符'}
"OK 启动未触发磁盘文件索引，没有操作个人安装和数据目录。"


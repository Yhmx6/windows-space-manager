param([string]$Destination='')
# 源码归档白名单。禁止用户数据、编译输出、测试运行目录和链接。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$root=(Resolve-Path -LiteralPath $PSScriptRoot).Path
$version=([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Encoding utf8 -Raw)).Project.PropertyGroup.Version
if (!$Destination) {$Destination=Join-Path $root ("dist\Windows空间管理器-"+$version+"-源码.zip")}
if(Test-Path -LiteralPath $Destination){throw "目标已存在，请换一个新路径。"}
$folder=Split-Path -Parent ([IO.Path]::GetFullPath($Destination))
if(!(Test-Path -LiteralPath $folder)){New-Item -ItemType Directory -Path $folder|Out-Null}
$files=[Collections.Generic.List[object]]::new()
function Add-ProjectInput {
    param([string]$Directory,[bool]$Top=$false)
    foreach($child in Get-ChildItem -LiteralPath $Directory -Force){
        if ($child.PSIsContainer){
            if($child.Name -in 'dist','bin','obj','.git','.vs','.idea'){continue}
            if($Top -and $child.Name -notin 'Docs','Tests','Evaluation','ThirdParty','SpaceManager'){throw "未知顶层目录 $($child.Name)"}
            if($child.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "不跟随链接 $($child.Name)"}
            Add-ProjectInput $child.FullName
        }else{
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "未知链接 $($child.Name)"}
            if($child.Name -notin '.gitignore','.gitattributes','.editorconfig','packages.lock.json','NuGet.Config','使用说明.html','Guide.template.html','index.html','browser-lab.mjs' -and
                $child.Extension -notin '.cs','.csproj','.xaml','.md','.props','.ps1','.manifest','.nsi','.ico','.png','.webp','.svg','.txt','.config'){
                throw "非法源文件类型 $($child.Name)"
            }
            if($child.Extension -eq '.webp' -and $child.DirectoryName -ne (Join-Path $root 'Docs\images')){throw '预览图只限 Docs/images'}
            if($child.Extension -eq '.svg'  -and $child.Name -notin 'pnpm.svg','huggingface.svg','puppeteer.svg'){throw '未列入清单的标志'}
            if($child.Extension -in '.png','.ico','.svg' -and $child.Directory.Name -ne 'Assets'){throw '图片只限程序 Assets'}
            $files.Add($child)
        }
    }
}
Add-ProjectInput $root $true
$zip=[IO.Compression.ZipFile]::Open([IO.Path]::GetFullPath($Destination),[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach($item in ($files | Sort-Object FullName)){
        $relative=[IO.Path]::GetRelativePath($root,$item.FullName).Replace('\','/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$item.FullName,$relative,[IO.Compression.CompressionLevel]::Optimal)
    }
}finally{$zip.Dispose()}
$zip=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($Destination))
try{
    if($files.Count -ne $zip.Entries.Count){throw '文件数不一致'}
    foreach($entry in $zip.Entries){
        $st=$entry.Open()
        try{$sha=(Get-FileHash -InputStream $st -Algorithm SHA256).Hash}finally{$st.Dispose()}
        if($sha -ne (Get-FileHash -LiteralPath (Join-Path $root $entry.FullName)).Hash){throw "文件不符 $($entry.FullName)"}
    }
}finally{$zip.Dispose()}
"源码 $version 共 $($files.Count) 个文件，压缩归档与工作树逐项相符。"
(Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash

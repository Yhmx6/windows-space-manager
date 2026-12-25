param([string]$Views=(Join-Path $PSScriptRoot 'images'))
$ErrorActionPreference='Stop'
$source=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Guide.template.html') -Encoding UTF8 -Raw
$names=@([regex]::Matches($source,'\{\{([a-z0-9-]+)\}\}') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
if($names.Count -lt 8){throw '缺少说明插图标记'}
foreach($image in $names){
  $asset=Join-Path $Views ($image+'.webp')
  $bytes=[IO.File]::ReadAllBytes($asset)
  if($bytes.Length -lt 1024 -or [Text.Encoding]::ASCII.GetString($bytes,0,4) -ne 'RIFF' -or [Text.Encoding]::ASCII.GetString($bytes,8,4) -ne 'WEBP'){throw "截图缺失或无效 $image"}
  $source=$source.Replace(('{{'+$image+'}}'),('data:image/webp;base64,'+[Convert]::ToBase64String($bytes)))
}
if($source -match '\{\{' -or [regex]::Matches($source,'data:image/webp;base64,').Count -ne $names.Count){throw '插图嵌入不完整'}
[IO.File]::WriteAllText((Join-Path (Split-Path -Parent $PSScriptRoot) '使用说明.html'),$source,[Text.UTF8Encoding]::new($false))
"离线使用说明已嵌入 $($names.Count) 张演示截图。"

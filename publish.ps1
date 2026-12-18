# コボルーペの配布用 zip を作る。
#   使い方: pwsh ./publish.ps1
#   結果  : dist/CoboLoupe-v<版>-win-x64.zip（CoboLoupe.exe・README.txt・sample/）
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$props = Get-Content Directory.Build.props
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw 'Directory.Build.props に Version がありません' }

$pub = 'dist/publish'
$stage = 'dist/stage'
$zip = "dist/CoboLoupe-v$version-win-x64.zip"
Remove-Item -Recurse -Force $pub, $stage -ErrorAction SilentlyContinue
if (Test-Path $zip) { Remove-Item -Force $zip }

dotnet test --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'テストが失敗しました' }

dotnet publish src/CoboLoupe.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $pub --nologo
if ($LASTEXITCODE -ne 0) { throw 'publish に失敗しました' }

New-Item -ItemType Directory -Force "$stage/CoboLoupe/sample" | Out-Null
Copy-Item "$pub/CoboLoupe.exe" "$stage/CoboLoupe/"
Copy-Item README.txt, LICENSE "$stage/CoboLoupe/"
Copy-Item sample/* "$stage/CoboLoupe/sample/"
Compress-Archive -Path "$stage/CoboLoupe" -DestinationPath $zip
Remove-Item -Recurse -Force $stage

$size = (Get-Item $zip).Length / 1MB
Write-Host ("作成しました: {0}（{1:N1} MB）" -f $zip, $size)

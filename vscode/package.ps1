# VS Code 拡張（.vsix）を作る。Node.js と .NET SDK が必要。
#   使い方: pwsh vscode/package.ps1            … Windows・Mac・Linux 用の 4 種
#           pwsh vscode/package.ps1 win32-x64  … 指定した種類だけ
#   結果  : dist/coboloupe-vscode-<版>-<種類>.vsix
param([string[]]$Targets = @('win32-x64', 'darwin-arm64', 'darwin-x64', 'linux-x64'))
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot/.."
$rids = @{ 'win32-x64' = 'win-x64'; 'darwin-arm64' = 'osx-arm64'; 'darwin-x64' = 'osx-x64'; 'linux-x64' = 'linux-x64' }
$version = (Get-Content vscode/package.json -Raw | ConvertFrom-Json).version
New-Item -ItemType Directory -Force dist | Out-Null
$dist = (Resolve-Path dist).Path

foreach ($target in $Targets) {
    $rid = $rids[$target]
    if (-not $rid) { throw "知らない種類です: $target" }
    $stage = "$dist/stage-vscode-$target"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    New-Item -ItemType Directory -Force $stage | Out-Null
    Copy-Item vscode/package.json, vscode/extension.js, vscode/server-client.js, vscode/icon.png, vscode/README.md, vscode/.vscodeignore, LICENSE $stage
    Copy-Item vscode/media $stage -Recurse
    dotnet publish src/CoboLoupe.Server -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$stage/server" --nologo
    if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました（$rid）" }
    $out = "$dist/coboloupe-vscode-$version-$target.vsix"
    Push-Location $stage
    try { npx --yes '@vscode/vsce@3' package --target $target --out $out }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "vsix の作成に失敗しました（$target）" }
    Remove-Item -Recurse -Force $stage
    Write-Host ("作成しました: {0}（{1:N1} MB）" -f $out, ((Get-Item $out).Length / 1MB))
}

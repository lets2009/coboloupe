# コボルーペの配布物を作る（Windows・Mac・Linux）。
#   使い方: pwsh ./publish.ps1            … 4 種すべて
#           pwsh ./publish.ps1 win-x64    … 指定した種類だけ（win-x64 / osx-arm64 / osx-x64 / linux-x64）
#   結果  : dist/CoboLoupe-v<版>-win-x64.zip      （CoboLoupe.exe・README.txt・LICENSE・sample/）
#           dist/CoboLoupe-v<版>-osx-arm64.zip    （CoboLoupe.app ほか。Apple シリコン用）
#           dist/CoboLoupe-v<版>-osx-x64.zip      （同。Intel Mac 用）
#           dist/CoboLoupe-v<版>-linux-x64.tar.gz
#   Mac・Linux 用の書庫は実行属性を付けるため packaging/pack.py（Python 3）で作る。
param([string[]]$Targets = @('win-x64', 'osx-arm64', 'osx-x64', 'linux-x64'))
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$props = Get-Content Directory.Build.props
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw 'Directory.Build.props に Version がありません' }
$python = (Get-Command python3 -ErrorAction SilentlyContinue) ?? (Get-Command python -ErrorAction SilentlyContinue)
if (($Targets | Where-Object { $_ -ne 'win-x64' }) -and -not $python) { throw 'Mac・Linux 用の書庫を作るには Python 3 が必要です' }

dotnet test --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'テストが失敗しました' }

New-Item -ItemType Directory -Force dist | Out-Null
$project = 'src/CoboLoupe.Desktop'

function Copy-Docs($dest) {
    New-Item -ItemType Directory -Force "$dest/sample" | Out-Null
    Copy-Item README.txt, LICENSE $dest
    Copy-Item sample/* "$dest/sample/"
}

foreach ($rid in $Targets) {
    $pub = "dist/publish-$rid"
    $stage = "dist/stage-$rid"
    Remove-Item -Recurse -Force $pub, $stage -ErrorAction SilentlyContinue
    Write-Host "== $rid"
    switch -Wildcard ($rid) {
        'win-*' {
            dotnet publish $project -c Release -r $rid --self-contained true `
                -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
                -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $pub --nologo
            if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました（$rid）" }
            $zip = "dist/CoboLoupe-v$version-$rid.zip"
            if (Test-Path $zip) { Remove-Item -Force $zip }
            New-Item -ItemType Directory -Force "$stage/CoboLoupe" | Out-Null
            Copy-Item "$pub/CoboLoupe.exe" "$stage/CoboLoupe/"
            Copy-Docs "$stage/CoboLoupe"
            Compress-Archive -Path "$stage/CoboLoupe" -DestinationPath $zip
            $out = $zip
        }
        'osx-*' {
            dotnet publish $project -c Release -r $rid --self-contained true -p:DebugType=none -o $pub --nologo
            if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました（$rid）" }
            $app = "$stage/CoboLoupe/CoboLoupe.app/Contents"
            New-Item -ItemType Directory -Force "$app/MacOS", "$app/Resources" | Out-Null
            Copy-Item "$pub/*" "$app/MacOS/" -Recurse
            (Get-Content packaging/macos/Info.plist -Raw).Replace('@VERSION@', $version) |
                Set-Content "$app/Info.plist" -Encoding utf8NoBOM -NoNewline
            Copy-Item packaging/macos/CoboLoupe.icns "$app/Resources/"
            Copy-Docs "$stage/CoboLoupe"
            $out = "dist/CoboLoupe-v$version-$rid.zip"
            $execs = @('CoboLoupe.app/Contents/MacOS/CoboLoupe')
            if (Test-Path "$app/MacOS/createdump") { $execs += 'CoboLoupe.app/Contents/MacOS/createdump' }
            & $python.Source packaging/pack.py zip "$stage/CoboLoupe" $out @execs
            if ($LASTEXITCODE -ne 0) { throw "書庫の作成に失敗しました（$rid）" }
        }
        'linux-*' {
            dotnet publish $project -c Release -r $rid --self-contained true `
                -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $pub --nologo
            if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました（$rid）" }
            New-Item -ItemType Directory -Force "$stage/CoboLoupe" | Out-Null
            Get-ChildItem $pub | Where-Object { $_.Name -eq 'CoboLoupe' -or $_.Extension -eq '.so' } | Copy-Item -Destination "$stage/CoboLoupe/"
            Copy-Docs "$stage/CoboLoupe"
            $out = "dist/CoboLoupe-v$version-$rid.tar.gz"
            & $python.Source packaging/pack.py tgz "$stage/CoboLoupe" $out 'CoboLoupe'
            if ($LASTEXITCODE -ne 0) { throw "書庫の作成に失敗しました（$rid）" }
        }
        default { throw "知らない種類です: $rid" }
    }
    Remove-Item -Recurse -Force $pub, $stage
    Write-Host ("作成しました: {0}（{1:N1} MB）" -f $out, ((Get-Item $out).Length / 1MB))
}

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8 # the program prints UTF-8, a Russian console reads it as 866
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$version = ([xml](Get-Content OneCAssist/OneCAssist.csproj -Encoding UTF8 -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version' }
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") { throw 'Tag and project version differ' }

function Test-OneCAssistBinary([string]$Path) {
    $actual = & $Path --version
    if ($LASTEXITCODE -or $actual -ne "OneCAssist $version") { throw "Version mismatch in $Path" }
    $report = & $Path --selftest
    if ($LASTEXITCODE -or !($report -match 'ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ')) {
        $report | Select-String 'FAIL'
        throw "Self-test failed in $Path"
    }
    "$actual — $(($report | Select-String '^ok').Count) проверок"
}

dotnet build OneCAssist -c Release --nologo -warnaserror
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Test-OneCAssistBinary './OneCAssist/bin/Release/net11.0-windows/OneCAssist.exe'
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_REF_TYPE -ne 'tag') { return }

$notes = Get-Content CHANGELOG.md -Encoding UTF8 -Raw
$match = [regex]::Match($notes, "(?ms)^## \[$([regex]::Escape($version))\][^\n]*\n(.+?)(?=^## |\z)")
if (!$match.Success) { throw "Missing changelog for $version" }
$dest = New-Item -ItemType Directory -Force "publish/$version/release"
$match.Groups[1].Value.Trim() | Set-Content (Join-Path $dest notes.md) -Encoding UTF8
$files = foreach ($mode in 'sc','fd') {
    $extra = if ($mode -eq 'sc') {
        # WPF UI Automation requires the native DirectWrite bridge to be extracted.
        @('--self-contained','true','-p:IncludeAllContentForSelfExtract=true','-p:EnableCompressionInSingleFile=true')
    } else { @('--self-contained','false') }
    dotnet publish OneCAssist -c Release -r win-x64 -p:PublishSingleFile=true -p:DebugType=none @extra -o "publish/$version/$mode" | Out-Host
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $suffix = if ($mode -eq 'sc') { '' } else { '-net11' }
    $exe = Copy-Item "publish/$version/$mode/OneCAssist.exe" (Join-Path $dest "OneCAssist-$version-win-x64$suffix.exe") -PassThru
    Test-OneCAssistBinary $exe.FullName | Out-Host
    $exe
}
$files | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)  $($_.Name)" } |
    Set-Content (Join-Path $dest SHA256SUMS.txt) -Encoding ASCII

param(
    [string]$GameDir = "D:\steam\steamapps\common\Slay the Spire 2",
    [switch]$Install,
    [ValidateSet("public", "public-beta")][string]$Branch = "public-beta"
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$DataDir = Join-Path $GameDir "data_sts2_windows_x86_64"
$OutDir = Join-Path $Root "dist\Sts2McpTeammate"
if ($Branch -eq "public") { $OutDir = Join-Path $Root "dist\public\Sts2McpTeammate" }
$gameVersion = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $GameDir "release_info.json") | ConvertFrom-Json).version
$expected = if ($Branch -eq "public") {
    "v0.111.1"
} else {
    $manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Root "Sts2McpTeammate.json") | ConvertFrom-Json
    "v$($manifest.min_game_version)"
}
if ($gameVersion -ne $expected) { throw "The $Branch build requires $expected game assemblies (found $gameVersion)." }
$OutDll = Join-Path $OutDir "Sts2McpTeammate.dll"

# Locate Roslyn csc.exe (VS 2022 / BuildTools)
$CscCandidates = @(
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
)
$Csc = $CscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
$compilerArgs = @()
if (-not $Csc) {
    $sdk = dotnet --list-sdks | Select-Object -Last 1
    if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw "Roslyn not found. Install a .NET SDK or Visual Studio." }
    $compilerArgs = @(Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll")
    $Csc = "dotnet"
}
if (-not (Test-Path (Join-Path $DataDir "sts2.dll"))) {
    throw "sts2.dll not found under $DataDir"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Reference .NET 9 runtime assemblies shipped with Slay the Spire 2 + game assemblies
$RefNames = @(
    "System.Private.CoreLib.dll",
    "System.Runtime.dll",
    "System.Collections.dll",
    "System.Collections.Concurrent.dll",
    "System.Linq.dll",
    "System.Text.Json.dll",
    "System.Text.Encodings.Web.dll",
    "System.Memory.dll",
    "System.Net.HttpListener.dll",
    "System.Net.Sockets.dll",
    "System.Diagnostics.Process.dll",
    "System.ComponentModel.Primitives.dll",
    "System.Net.Primitives.dll",
    "System.Net.WebHeaderCollection.dll",
    "System.Private.Uri.dll",
    "Microsoft.Win32.Primitives.dll",
    "System.Collections.Specialized.dll",
    "System.Threading.dll",
    "System.Threading.Thread.dll",
    "System.Threading.ThreadPool.dll",
    "System.Console.dll",
    "netstandard.dll",
    "GodotSharp.dll",
    "0Harmony.dll",
    "sts2.dll"
)

$RspFile = [IO.Path]::GetTempFileName()
$RspLines = New-Object System.Collections.Generic.List[string]
$RspLines.Add("-target:library")
$RspLines.Add("-langversion:latest")
$RspLines.Add("-nullable:enable")
$RspLines.Add("-nostdlib+")
$RspLines.Add("-optimize+")
$RspLines.Add("-debug:portable")
$RspLines.Add("-deterministic+")
$RspLines.Add(('-pathmap:"{0}=/_/Sts2McpTeammate"' -f $Root))
if ($Branch -eq "public") { $RspLines.Add("-define:STS2_PUBLIC") }
$RspLines.Add("-out:`"$OutDll`"")

foreach ($r in $RefNames) {
    $full = Join-Path $DataDir $r
    if (Test-Path $full) {
        $RspLines.Add("-r:`"$full`"")
    } else {
        Write-Warning "Reference not found (skipped): $full"
    }
}

$Sources = Get-ChildItem (Join-Path $Root "src") -Filter "*.cs" | Sort-Object Name
foreach ($s in $Sources) {
    $RspLines.Add("`"$($s.FullName)`"")
}

[System.IO.File]::WriteAllLines($RspFile, $RspLines, [System.Text.UTF8Encoding]::new($false))

Write-Host "Compiling with Roslyn: $Csc"
try { & $Csc @compilerArgs -noconfig "@$RspFile" } finally { Remove-Item -LiteralPath $RspFile }
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Copy-Item (Join-Path $Root "Sts2McpTeammate.json") (Join-Path $OutDir "Sts2McpTeammate.json") -Force
if ($Branch -eq "public") {
    $path = Join-Path $OutDir "Sts2McpTeammate.json"
    $manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
    $manifest.min_game_version = $expected.TrimStart('v')
    [IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
}

Write-Host "Build succeeded: $OutDll"

if ($Install) {
    $ModInstallDir = Join-Path $GameDir "mods\Sts2McpTeammate"
    New-Item -ItemType Directory -Force -Path $ModInstallDir | Out-Null
    Copy-Item (Join-Path $OutDir "*") $ModInstallDir -Force
    Write-Host "Installed mod to: $ModInstallDir"
}

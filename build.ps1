param(
    [string]$GameDir = "D:\steam\steamapps\common\Slay the Spire 2",
    [switch]$Install
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$DataDir = Join-Path $GameDir "data_sts2_windows_x86_64"
$OutDir = Join-Path $Root "dist\Sts2McpTeammate"
$OutDll = Join-Path $OutDir "Sts2McpTeammate.dll"

# Locate Roslyn csc.exe (VS 2022 / BuildTools)
$CscCandidates = @(
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe",
    "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
)
$Csc = $CscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $Csc) {
    throw "Roslyn csc.exe not found. Please install Visual Studio 2022 or .NET 9 SDK."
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

$RspFile = Join-Path $Root "build.rsp"
$RspLines = New-Object System.Collections.Generic.List[string]
$RspLines.Add("-target:library")
$RspLines.Add("-langversion:latest")
$RspLines.Add("-nullable:enable")
$RspLines.Add("-nostdlib+")
$RspLines.Add("-optimize+")
$RspLines.Add("-debug:portable")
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
& $Csc -noconfig "@$RspFile"
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Copy-Item (Join-Path $Root "Sts2McpTeammate.json") (Join-Path $OutDir "Sts2McpTeammate.json") -Force
Remove-Item $RspFile -Force -ErrorAction SilentlyContinue

Write-Host "Build succeeded: $OutDll"

if ($Install) {
    $ModInstallDir = Join-Path $GameDir "mods\Sts2McpTeammate"
    New-Item -ItemType Directory -Force -Path $ModInstallDir | Out-Null
    Copy-Item (Join-Path $OutDir "*") $ModInstallDir -Force
    Write-Host "Installed mod to: $ModInstallDir"
}

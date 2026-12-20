<#
.SYNOPSIS
  Builds a tuned e_sqlite3.dll (the native SQLite library NkkinSqlite loads) for Windows from the SQLite amalgamation.

.DESCRIPTION
  Run from a "Developer PowerShell for VS" (cl.exe on PATH; pick the x64 or ARM64 developer environment).
  Profiles reproduce the feature set of the e_sqlite3 shipped in the "SQLite" NuGet package:
    compat  same options as the shipped build, /O2
    tuned   compat + DEFAULT_MEMSTATUS=0, MAX_EXPR_DEPTH=0, USE_ALLOCA        (no behaviour change for the ORM)
    max     tuned + THREADSAFE=2 (no SQLite mutexes): only when each connection is used by one thread at a time
            (SQLiteAsyncConnection and the read pool guarantee this).
  Output: native\out\win-<arch>\e_sqlite3.dll. See native\README.md.

.EXAMPLE
  .\native\build.ps1 -Profile tuned -Version 3.55.0 -Year 2026
.EXAMPLE
  .\native\build.ps1 -Profile max -SqliteSrc C:\src\sqlite-amalgamation
#>
param(
    [Alias('Profile')] [ValidateSet('compat', 'tuned', 'max')] [string] $BuildProfile = 'tuned',
    [string] $Version = '3.55.0',
    [int] $Year = 2026,
    [string] $SqliteSrc
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$work = Join-Path $here 'obj'
New-Item -ItemType Directory -Force $work | Out-Null

if (-not $SqliteSrc) {
    $p = $Version.Split('.')
    $num = '{0}{1:00}{2:00}00' -f [int]$p[0], [int]$p[1], [int]($(if ($p.Length -gt 2) { $p[2] } else { 0 }))
    $SqliteSrc = Join-Path $work "sqlite-amalgamation-$num"
    if (-not (Test-Path (Join-Path $SqliteSrc 'sqlite3.c'))) {
        $url = "https://www.sqlite.org/$Year/sqlite-amalgamation-$num.zip"
        Write-Host "Downloading $url"
        Invoke-WebRequest $url -OutFile (Join-Path $work 'amalgamation.zip')
        Expand-Archive (Join-Path $work 'amalgamation.zip') -DestinationPath $work -Force
    }
}
if (-not (Test-Path (Join-Path $SqliteSrc 'sqlite3.c'))) { throw "sqlite3.c not found in $SqliteSrc" }

$compat = @(
    '/DNDEBUG', '/DSQLITE_THREADSAFE=1', '/DSQLITE_DEFAULT_FOREIGN_KEYS=1', '/DSQLITE_DQS=0',
    '/DSQLITE_ENABLE_FTS3', '/DSQLITE_ENABLE_FTS3_PARENTHESIS', '/DSQLITE_ENABLE_FTS4', '/DSQLITE_ENABLE_FTS5',
    '/DSQLITE_ENABLE_RTREE', '/DSQLITE_ENABLE_GEOPOLY', '/DSQLITE_ENABLE_COLUMN_METADATA', '/DSQLITE_ENABLE_MATH_FUNCTIONS',
    '/DSQLITE_ENABLE_PREUPDATE_HOOK', '/DSQLITE_ENABLE_SESSION', '/DSQLITE_ENABLE_SNAPSHOT', '/DSQLITE_LIKE_DOESNT_MATCH_BLOBS',
    '/DSQLITE_API=__declspec(dllexport)', '/DSQLITE_WIN32_MALLOC'
)
$tuned = @('/DSQLITE_DEFAULT_MEMSTATUS=0', '/DSQLITE_MAX_EXPR_DEPTH=0', '/DSQLITE_USE_ALLOCA', '/FI', 'malloc.h', '/Dalloca=_alloca')
$defs = switch ($BuildProfile) {
    'compat' { $compat }
    'tuned' { $compat + $tuned }
    'max' { ($compat | ForEach-Object { $_ -replace 'SQLITE_THREADSAFE=1', 'SQLITE_THREADSAFE=2' }) + $tuned }
}

$arch = if ($env:VSCMD_ARG_TGT_ARCH) { $env:VSCMD_ARG_TGT_ARCH } else { 'x64' }
$out = Join-Path $here "out\win-$arch"
New-Item -ItemType Directory -Force $out | Out-Null

& cl.exe /nologo /O2 /GL /LD @defs (Join-Path $SqliteSrc 'sqlite3.c') /Fo"$work\" /Fe"$out\e_sqlite3.dll" /link /LTCG
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed ($LASTEXITCODE)" }
Write-Host "Built $BuildProfile profile for win-$arch -> $out"

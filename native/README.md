# Tuned native SQLite for NkkinSqlite

NkkinSqlite (both providers) loads the native library **`e_sqlite3`**. By default it comes from the `SQLite` NuGet
package. These scripts build your own copy from the official SQLite amalgamation, with the **same feature set** as
the shipped binary (foreign keys on by default, `DQS=0`, FTS3/4/5, R*Tree, Geopoly, session, snapshot, math functions,
column metadata). Swapping it in changes speed, not behaviour.

| Profile | Adds | Safe for |
|---|---|---|
| `compat` | nothing (same options as shipped, compiled `-O2`/`/O2`) | everything |
| `tuned` | `DEFAULT_MEMSTATUS=0`, `MAX_EXPR_DEPTH=0`, `USE_ALLOCA` | everything (`sqlite3_memory_used()` then reports 0) |
| `max` | `tuned` + `THREADSAFE=2` (no SQLite mutexes) | apps where each connection is used by one thread at a time: `SQLiteAsyncConnection` (calls are serialized) and the read pool guarantee this. A plain `SQLiteConnection` shared across threads without your own lock does **not**, so don't use `max` then. |

## Measured effect

Linux x64, .NET 9, same SQLite 3.54.1 source and compiler for every column (µs per operation, lower is better,
NkkinSoft.Sqlite provider):

| Workload | shipped 3.53.4 | `compat`-like 3.54.1 | `tuned` | `max` |
|---|---:|---:|---:|---:|
| Point read | 0.340 | 0.327 | 0.279 | 0.197 |
| Get object by PK | 0.626 | 0.505 | 0.459 | 0.468 |
| Map 128 rows | 12.5 | 11.3 | 11.9 | 6.9 |
| Map 1,000 rows (7 columns) | 336 | 250 | 255 | 183 |
| Single-row update | 0.892 | 0.709 | 0.612 | 0.520 |
| Insert 1,000 rows in a transaction | 894 | 773 | 696 | 608 |

(The 3.54.1 baseline column was built before the feature flags above were finalized: it lacks the default-foreign-keys
and Geopoly options, which these workloads do not touch.)

Compiling SQLite yourself with `-O2` is already 10–25% faster than the shipped binary on this machine. `tuned` takes
another 9–17% off per-call work, and `max` removes all SQLite mutex traffic, which is 27–40% faster on row mapping.
Rows differ by about ±5% from run to run.

## Build

```bash
# Linux / macOS (gcc or clang)
native/build.sh tuned 3.55.0 2026          # profile, SQLite version, release year (for the sqlite.org URL)
SQLITE_SRC=~/src/sqlite native/build.sh max # or use an amalgamation you already have
```
```powershell
# Windows: Developer PowerShell for VS (x64 or ARM64 environment)
.\native\build.ps1 -Profile tuned -Version 3.55.0 -Year 2026
```
Output: `native/out/<rid>/` (`e_sqlite3.dll`, `libe_sqlite3.so` or `libe_sqlite3.dylib`, a universal binary on macOS).
The CI workflow (`.github/workflows/ci.yml`) builds all three platforms and uploads them as artifacts.

## Use it in an app

Exclude the stock native files and ship yours next to the app (verified: the app then reports
`sqlite_version()` = your build):

```xml
<ItemGroup>
  <!-- keep the managed parts, drop the stock e_sqlite3 binaries -->
  <PackageReference Include="SQLite" Version="3.55.0" ExcludeAssets="native" />

  <!-- Windows x64 -->
  <None Include="$(MSBuildThisFileDirectory)native/out/win-x64/e_sqlite3.dll"
        Link="e_sqlite3.dll" CopyToOutputDirectory="PreserveNewest" Condition="$([MSBuild]::IsOSPlatform('Windows'))" />
  <!-- Linux x64 -->
  <None Include="$(MSBuildThisFileDirectory)native/out/linux-x64/libe_sqlite3.so"
        Link="libe_sqlite3.so" CopyToOutputDirectory="PreserveNewest" Condition="$([MSBuild]::IsOSPlatform('Linux'))" />
  <!-- macOS (universal) -->
  <None Include="$(MSBuildThisFileDirectory)native/out/osx/libe_sqlite3.dylib"
        Link="libe_sqlite3.dylib" CopyToOutputDirectory="PreserveNewest" Condition="$([MSBuild]::IsOSPlatform('OSX'))" />
</ItemGroup>
```

For self-contained or RID-specific publishing, include only the binary for the target RID. Mobile targets
(Android, iOS) keep using the stock package unless you add cross-compilation.

Check what is loaded at runtime:

```csharp
db.ExecuteScalar<string>("select sqlite_version()");
db.ExecuteScalar<int>("select sqlite_compileoption_used('DEFAULT_MEMSTATUS=0')"); // 1 for tuned/max
```

## NuGet package: NkkinSoft.Sqlite.Native.Tuned

Instead of copying binaries by hand, reference the package built from these scripts (`native/package/`):

```xml
<PackageReference Include="NkkinSoft.Sqlite.Native.Tuned" Version="3.55.0" />
```

It carries the `tuned` profile for win-x64/x86/arm64, linux-x64/arm64, linux-musl-x64 and osx-arm64/x64, and its
build targets remove the stock `e_sqlite3` for exactly those RIDs (Android/iOS and other architectures keep the
stock library). Opt out with `<NkkinSqliteUseTunedNative>false</NkkinSqliteUseTunedNative>`. CI (`native` and
`native-package` jobs) builds every RID, packs, and runs the test suite against the package; to pack locally from
whatever is in `native/out/`:

```bash
dotnet pack native/package/NkkinSoft.Sqlite.Native.Tuned.csproj -c Release -o artifacts -p:RequireAllRids=false
```

Cross-compiling Linux arm64 from x64: `TARGET_RID=linux-arm64 CC=aarch64-linux-gnu-gcc native/build.sh tuned`.

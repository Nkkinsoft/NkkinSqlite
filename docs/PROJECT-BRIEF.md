# Task: Fork and modernize the .NET SQLite stack — ship the final ORM as NkkinSoft.Sqlite

## Overview
This is a two-library project, done as one coordinated effort because the second depends on the first:

1. **Interop layer** — fork of https://github.com/ericsink/SQLitePCL.raw (Apache 2.0): the low-level P/Invoke layer binding to the native SQLite C API. Every allocation and marshaling cost here is multiplied by every query the ORM runs, so this is the performance foundation and must be modernized first, or at least stabilized first. Internal/package name: **NkkinSoft.Sqlite.Raw** (so the branding is consistent top to bottom).
2. **ORM layer** — fork of https://github.com/praeclarum/sqlite-net (MIT): the reflection-based SQLite ORM (`SQLite.cs` + `SQLiteAsync.cs`) sitting on top of #1. This is the public-facing deliverable, shipped as **`NkkinSoft.Sqlite`**.

Goal for both: modernized, faster, lighter, targeting **net11.0** and **C# 15**, keeping each library's core value intact while removing historical baggage and adopting modern .NET idioms (source generators, `Span<T>`, `LibraryImport`, full nullable reference types, trimming/AOT compatibility).

Build the interop layer to a stable public API first, then build the ORM against it, so the ORM work isn't redone against a moving dependency.

---

## PART 1: NkkinSoft.Sqlite.Raw (interop layer fork)

### 1.0 Understand before changing
- Clone, build, run the existing SQLitePCL.raw test suite as baseline.
- Map the architecture: the `raw` interface layer (`ISQLite3Provider` and friends), the "batteries" packages (native SQLite build per platform/arch), the provider-selection mechanism (`SetProvider(...)`).
- Identify every P/Invoke declaration (`[DllImport]`) and every marshaling point: `byte[]`/`IntPtr`/`string` conversions, UTF-8/UTF-16 conversions, buffer copies.
- Note current TFM matrix and native asset packaging (`runtimes/<rid>/native/`) per platform.
- Check upstream for existing .NET 11/AOT-related issues or PRs before duplicating work.

### 1.1 Project and language modernization
- Add a clean **net11.0** target. List what's currently supported before dropping any other TFM — ask first.
- `LangVersion latest`, nullable reference types enabled throughout, central package management, SDK-style projects.
- Replace hand-written marshaling with `Span<T>`/`ReadOnlySpan<byte>`/`ReadOnlySpan<char>`-based APIs to cut intermediate array allocations for text/blob columns.

### 1.2 P/Invoke modernization
1. Convert every `[DllImport]` to `[LibraryImport]` (source-generated P/Invoke) — trim/NativeAOT-compatible by construction, faster for high-frequency calls.
2. Switch `string`/`byte[]` marshaling to explicit UTF-8 (`[MarshalAs(UnmanagedType.LPUTF8Str)]` or manual `Span<byte>` encode/decode) — SQLite's native API is UTF-8-native; avoid UTF-16 round-trips in hot paths (`sqlite3_bind_text`/`sqlite3_column_text`).
3. Expose `Span<byte>`/`ReadOnlySpan<byte>`-returning accessors for blob/text columns that read SQLite's internal buffer directly where lifetime rules allow — respect SQLite's documented pointer-validity windows exactly, no use-after-free shortcuts.
4. Ensure every provider assembly is `IsAotCompatible` and `IsTrimmable`; remove reflection-based provider registration in favor of static/explicit alternatives.
5. Re-examine `SetProvider`'s dispatch cost; consider static dispatch (provider as generic type parameter) if it removes per-call overhead without losing the ability to swap native builds.

### 1.3 Native batteries review
- Audit bundled native SQLite version; pin to latest stable unless there's a stated reason not to.
- Confirm native build flags (`SQLITE_ENABLE_FTS5`, `SQLITE_THREADSAFE`, JSON support, etc.) against what consumers actually need — confirm with me before changing.
- Confirm RID coverage still matches .NET 11 support; drop dead RIDs explicitly.

### 1.4 Testing and verification
- Full test suite passing on net11.0 across providers.
- NativeAOT publish-and-run smoke tests per major buildable RID.
- BenchmarkDotNet: parameter binding, row reading, prepare/step/finalize loop — old (`DllImport`) vs. new (`LibraryImport`/`Span`). Report allocations and time.

### 1.5 Output for Part 1
README, benchmark tables, list of dropped RIDs/TFMs with reasons, native build-flag changes, known limitations.

---

## PART 2: NkkinSoft.Sqlite (the ORM — the final shipped library)

### 2.0 Baseline and inventory
- Clone, build, run the sqlite-net test suite as baseline.
- Read `SQLite.cs`/`SQLiteAsync.cs` fully; map the public API surface (the compatibility contract), current TFMs, every reflection call in the mapping path, and how async is currently implemented (likely `Task.Run`-wrapping — confirm).
- Confirm Part 1's public API is stable enough to build against.

### 2.1 Language and project modernization
- Single `net11.0` TFM (confirm before dropping others), `LangVersion latest`, full nullable reference types — fix warnings properly.
- Central package management, SDK-style project, `IsTrimmable`/`IsAotCompatible` by design.
- C# 15 features where they genuinely help: `file`-scoped internal types, primary constructors for option/config types, collection expressions, `required` members, pattern matching/switch expressions in SQL type-affinity mapping, `Span<T>`/`ref struct` for SQL string building and parameter binding.

### 2.2 Make it faster and lighter
1. Replace per-row `PropertyInfo.GetValue/SetValue` with compiled expression trees or cached `Func<>`/`Action<>` delegates per `TableMapping`.
2. Add a source-generator-based mapping path (new project `NkkinSoft.Sqlite.SourceGenerators`) for compile-time-generated, zero-reflection, fully AOT/trim-safe table mappings — keep the reflection path as fallback for unannotated types.
3. Reduce allocations in the hot path: SQL string building, parameter-binding boxing, LINQ `TableQuery<T>` expression-tree walking.
4. Re-examine the async wrapper; decide and document whether true async SQLite APIs (if Part 1 exposes them) are worth adopting.
5. BenchmarkDotNet before/after: single insert, bulk insert (in/out of transaction), full-table select into POCOs, filtered LINQ query, update. Keep benchmarks in `benchmarks/` for regression tracking, and include a second comparison showing the compounding effect of the Part 1 interop improvements underneath.

### 2.3 Architecture cleanup
- Split the monolithic file into logical files/namespaces (connection, table mapping, query building, attributes, exceptions).
- Modern exception types, no swallowed errors.
- Keep `[Table]`/`[Column]`/`[PrimaryKey]`/`[Indexed]` attributes for compatibility; source generator reads the same attributes so both paths behave identically.
- Fix known nullable-value-type handling issues from upstream.

### 2.4 Compatibility and migration
- Preserve public API/behavior as closely as possible; document every intentional breaking change in `BREAKING-CHANGES.md`.
- Check praeclarum/sqlite-net's open issues/PRs (existing ".NET 8 upgrade" PR, MAUI debug-mode query slowness, generic insert methods, custom column type extensibility) and adapt relevant proposals.
- Use `SQLite.Framework` only as a performance/design reference, not a code source.

### 2.5 Testing and verification
- Full ported test suite passing on net11.0, built against NkkinSoft.Sqlite.Raw.
- Tests for the source-generator path, trimming smoke test, NativeAOT smoke test, nullable-reference edge cases.
- Validate against a real consumer app (console + MAUI Android/iOS if feasible) with the trimmed/AOT build actually running.

### 2.6 Branding and packaging — NkkinSoft.Sqlite
This is the public deliverable, so give it a proper identity:

**Naming**
- NuGet package id: `NkkinSoft.Sqlite` (core ORM), `NkkinSoft.Sqlite.SourceGenerators` (generator), `NkkinSoft.Sqlite.Raw` (the Part 1 interop fork), with matching native batteries packages (e.g. `NkkinSoft.Sqlite.Raw.Batteries`).
- Root namespace: `NkkinSoft.Sqlite`.
- Assembly titles/descriptions, `PackageTags` (sqlite, orm, dotnet11, source-generator, aot, trimming), `RepositoryUrl`, `PackageProjectUrl`, `Authors`/`Company` set to NkkinSoft, `PackageLicenseExpression` kept as MIT (sqlite-net's original license) with a `THIRD-PARTY-NOTICES.md` crediting Frank Krueger/praeclarum (sqlite-net) and Eric Sink (SQLitePCL.raw, Apache 2.0) clearly and prominently — this is a derivative work and both must be credited correctly per their licenses.

**Icon**
- Design a `icon.png` (NuGet requires 128×128 minimum, PNG, square) representing: a stylized SQLite/database cylinder or a lightning-bolt-through-a-container motif (fast + embedded), in a simple modern flat-vector style — not a literal photo, not a copy of SQLite's own or sqlite-net's logo (neither should be reused or imitated; this needs to be an original mark for NkkinSoft.Sqlite).
- If this session has image-generation or vector-drawing tooling available, produce the icon as clean SVG first, then rasterize to the PNG sizes NuGet and GitHub need (128×128 for the `.nuspec`/`PackageIcon`, plus a larger 512×512 source for README/social use).
- Wire it into the `.csproj` via `<PackageIcon>icon.png</PackageIcon>` with the file included and packed (`<None Include="icon.png" Pack="true" PackagePath=""/>`).

**README.md** (root of the repo, and mirrored as the NuGet `PackageReadmeFile`)
Structure it as:
1. Title + icon + one-line pitch ("A modern, fast, source-generator-powered SQLite ORM for .NET 11")
2. Badges: NuGet version, build status, license, target framework
3. "Why NkkinSoft.Sqlite" — 3-5 bullets on what's different from sqlite-net-pcl (source-generated mappings, AOT/trim-ready, net11.0/C#15, benchmarked gains)
4. Quick start: install command, a minimal POCO + attribute example, sync and async query examples
5. Source-generator usage example (opt-in attribute or marker, generated mapping behind the scenes)
6. Benchmark table (from Phase 2.2) vs. original sqlite-net-pcl
7. Migration guide from `sqlite-net-pcl` (link to `BREAKING-CHANGES.md`)
8. AOT/trimming notes — how to publish trimmed/AOT and what to expect
9. Supported platforms/TFMs
10. Credits section: explicit attribution to sqlite-net (praeclarum) and SQLitePCL.raw (ericsink), with license links
11. Contributing + License (MIT) sections

Also produce: `CONTRIBUTING.md`, `BREAKING-CHANGES.md`, `THIRD-PARTY-NOTICES.md`, and a repo description/topics list for GitHub (topics: `sqlite`, `orm`, `dotnet`, `source-generator`, `aot`, `csharp`).

### 2.7 Output for Part 2
1. The README and branding assets above, committed.
2. Benchmark results table (old sqlite-net-pcl vs. NkkinSoft.Sqlite), plus the compounded Part 1 comparison.
3. List of known limitations or deliberately-not-ported features, with reasoning.
4. Confirmation that `NkkinSoft.Sqlite`, `NkkinSoft.Sqlite.Raw`, and `NkkinSoft.Sqlite.SourceGenerators` package ids are free on NuGet.org before first publish (check, don't assume).

---

## Rules (apply to both parts)
- Don't break public APIs silently — call out every breaking change explicitly.
- Don't drop platform/RID/TFM support without listing it for approval.
- Every performance claim needs a number (time + allocations), not an adjective.
- Respect SQLite's pointer-lifetime contracts exactly for zero-copy `Span`-based reads.
- Attribution is not optional: sqlite-net (MIT, praeclarum/Frank Krueger) and SQLitePCL.raw (Apache 2.0, Eric Sink) must both be credited clearly in `THIRD-PARTY-NOTICES.md` and the README, with their original license texts preserved per their terms.
- The new icon/branding must be original — do not reuse or closely imitate the SQLite trademark/logo or sqlite-net's own branding.
- Don't drop the reflection-based mapping path entirely — the source generator is additive, not a forced rewrite for every consumer.
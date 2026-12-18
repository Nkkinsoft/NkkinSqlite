#!/usr/bin/env bash
# Builds a tuned e_sqlite3 (the native SQLite library NkkinSqlite loads) for Linux or macOS from the official
# SQLite amalgamation.
#
#   native/build.sh [compat|tuned|max] [sqlite-version] [release-year]
#   native/build.sh tuned 3.55.0 2026            # downloads sqlite-amalgamation-3550000.zip from sqlite.org
#   SQLITE_SRC=/path/to/dir native/build.sh max  # uses an existing sqlite3.c / sqlite3.h
#
# Profiles (all reproduce the feature set of the e_sqlite3 shipped in the "SQLite" NuGet package, so swapping the
# library changes speed, not behaviour):
#   compat  same options as the shipped build, compiled with -O2
#   tuned   compat + DEFAULT_MEMSTATUS=0, MAX_EXPR_DEPTH=0, USE_ALLOCA          (no behaviour change for the ORM)
#   max     tuned + THREADSAFE=2: no SQLite mutexes. Only safe when every connection is used by one thread at a
#           time: SQLiteAsyncConnection and the read pool guarantee this; a sync SQLiteConnection shared across
#           threads without your own locking does not.
#
# Output: native/out/<rid>/libe_sqlite3.(so|dylib). See native/README.md for using it in an app, and
# native/package/ for the NkkinSoft.Sqlite.Native.Tuned NuGet package built from these outputs.
set -euo pipefail

PROFILE="${1:-tuned}"
VERSION="${2:-3.55.0}"
YEAR="${3:-2026}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WORK="$HERE/obj"
mkdir -p "$WORK"

# ---------------------------------------------------------------- sources
if [[ -n "${SQLITE_SRC:-}" ]]; then
  SRC="$SQLITE_SRC"
else
  IFS=. read -r MA MI PA <<<"$VERSION"
  NUM=$(printf "%d%02d%02d00" "$MA" "$MI" "${PA:-0}")
  SRC="$WORK/sqlite-amalgamation-$NUM"
  if [[ ! -f "$SRC/sqlite3.c" ]]; then
    URL="https://www.sqlite.org/$YEAR/sqlite-amalgamation-$NUM.zip"
    echo "Downloading $URL"
    curl -fsSL "$URL" -o "$WORK/amalgamation.zip" || { echo "Download failed: check version/year on https://www.sqlite.org/download.html"; exit 1; }
    unzip -q -o "$WORK/amalgamation.zip" -d "$WORK"
  fi
fi
[[ -f "$SRC/sqlite3.c" ]] || { echo "sqlite3.c not found in $SRC"; exit 1; }

# ---------------------------------------------------------------- options
COMPAT=(
  -DNDEBUG -DSQLITE_THREADSAFE=1 -DSQLITE_DEFAULT_FOREIGN_KEYS=1 -DSQLITE_DQS=0
  -DSQLITE_ENABLE_FTS3 -DSQLITE_ENABLE_FTS3_PARENTHESIS -DSQLITE_ENABLE_FTS4 -DSQLITE_ENABLE_FTS5
  -DSQLITE_ENABLE_RTREE -DSQLITE_ENABLE_GEOPOLY -DSQLITE_ENABLE_COLUMN_METADATA -DSQLITE_ENABLE_MATH_FUNCTIONS
  -DSQLITE_ENABLE_PREUPDATE_HOOK -DSQLITE_ENABLE_SESSION -DSQLITE_ENABLE_SNAPSHOT -DSQLITE_LIKE_DOESNT_MATCH_BLOBS
  -DHAVE_USLEEP=1
)
TUNED=(-DSQLITE_DEFAULT_MEMSTATUS=0 -DSQLITE_MAX_EXPR_DEPTH=0 -DSQLITE_USE_ALLOCA)
case "$PROFILE" in
  compat) DEFS=("${COMPAT[@]}") ;;
  tuned)  DEFS=("${COMPAT[@]}" "${TUNED[@]}") ;;
  max)    DEFS=("${COMPAT[@]/-DSQLITE_THREADSAFE=1/-DSQLITE_THREADSAFE=2}" "${TUNED[@]}") ;;
  *) echo "Unknown profile '$PROFILE' (compat|tuned|max)"; exit 1 ;;
esac

# ---------------------------------------------------------------- compile
case "$(uname -s)" in
  Linux)
    ARCH=$(uname -m); [[ "$ARCH" == "x86_64" ]] && ARCH=x64; [[ "$ARCH" == "aarch64" ]] && ARCH=arm64
    LIBC=""; ldd --version 2>&1 | grep -qi musl && LIBC="-musl"
    # Cross-compiling: TARGET_RID=linux-arm64 CC=aarch64-linux-gnu-gcc native/build.sh tuned
    RID="${TARGET_RID:-linux$LIBC-$ARCH}"; OUT="$HERE/out/$RID"; mkdir -p "$OUT"
    ${CC:-gcc} -O2 -fPIC -shared -fvisibility=default "${DEFS[@]}" "$SRC/sqlite3.c" -o "$OUT/libe_sqlite3.so" -lpthread -lm -ldl
    ;;
  Darwin)
    RID="osx"; OUT="$HERE/out/$RID"; mkdir -p "$OUT"
    ${CC:-clang} -O2 -dynamiclib -arch arm64 -arch x86_64 -install_name @rpath/libe_sqlite3.dylib \
      "${DEFS[@]}" "$SRC/sqlite3.c" -o "$OUT/libe_sqlite3.dylib"
    ;;
  *) echo "Use native/build.ps1 on Windows."; exit 1 ;;
esac

echo "Built $PROFILE profile for $RID -> $OUT"

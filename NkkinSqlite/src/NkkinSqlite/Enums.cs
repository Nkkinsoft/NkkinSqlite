//
// Copyright (c) 2024 Nkkin
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using System;

namespace NkkinSqlite;

/// <summary>
/// SQLite result codes (subset of SQLitePCL.raw.SQLiteErrorCode).
/// </summary>
public enum Result
{
    /// <summary>Successful result</summary>
    OK = 0,

    /// <summary>SQL error or missing database</summary>
    Error = 1,

    /// <summary>Internal logic error in SQLite</summary>
    Internal = 2,

    /// <summary>Access permission denied</summary>
    Perm = 3,

    /// <summary>Callback routine requested an abort</summary>
    Abort = 4,

    /// <summary>The database file is locked</summary>
    Busy = 5,

    /// <summary>A table in the database is locked</summary>
    Locked = 6,

    /// <summary>A malloc() failed</summary>
    NoMem = 7,

    /// <summary>Attempt to write a readonly database</summary>
    ReadOnly = 8,

    /// <summary>Operation terminated by sqlite3_interrupt()</summary>
    Interrupt = 9,

    /// <summary>Some kind of disk I/O error occurred</summary>
    IOError = 10,

    /// <summary>The database disk image is malformed</summary>
    Corrupt = 11,

    /// <summary>Unknown opcode in sqlite3_file_control()</summary>
    NotFound = 12,

    /// <summary>Insertion failed because database is full</summary>
    Full = 13,

    /// <summary>Unable to open the database file</summary>
    CannotOpen = 14,

    /// <summary>Database lock protocol error</summary>
    Protocol = 15,

    /// <summary>Database is empty</summary>
    Empty = 16,

    /// <summary>The database schema changed</summary>
    Schema = 17,

    /// <summary>String or BLOB exceeds size limit</summary>
    TooBig = 18,

    /// <summary>Abort due to constraint violation</summary>
    Constraint = 19,

    /// <summary>Data type mismatch</summary>
    Mismatch = 20,

    /// <summary>Library used incorrectly</summary>
    Misuse = 21,

    /// <summary>Uses OS features not supported on host</summary>
    NoLFS = 22,

    /// <summary>Authorization denied</summary>
    Auth = 23,

    /// <summary>Auxiliary database format error</summary>
    Format = 24,

    /// <summary>2nd parameter to sqlite3_bind out of range</summary>
    Range = 25,

    /// <summary>File opened that is not a database file</summary>
    NotADB = 26,

    /// <summary>Notifications from sqlite3_log()</summary>
    Notice = 27,

    /// <summary>sqlite3_step() has another row ready</summary>
    Row = 100,

    /// <summary>sqlite3_step() has finished executing</summary>
    Done = 101,
}

/// <summary>
/// SQLite extended result codes.
/// </summary>
public enum ExtendedResult
{
    /// <summary>No extended error</summary>
    None = 0,

    /// <summary>NOT NULL constraint failed</summary>
    ConstraintNotNull = 275,

    /// <summary>UNIQUE constraint failed</summary>
    ConstraintUnique = 2067,

    /// <summary>CHECK constraint failed</summary>
    ConstraintCheck = 3859,

    /// <summary>PRIMARY KEY constraint failed</summary>
    ConstraintPrimaryKey = 5651,

    /// <summary>FOREIGN KEY constraint failed</summary>
    ConstraintForeignKey = 7443,

    /// <summary>UNIQUE constraint failed (index)</summary>
    ConstraintUniqueIndex = 2067,

    /// <summary>Database is busy</summary>
    BusyRecovery = 261,

    /// <summary>Database is busy (snapshot)</summary>
    BusySnapshot = 517,

    /// <summary>Cannot open database (read-only)</summary>
    CannotOpenReadOnly = 1040,

    /// <summary>Cannot open database (ISDIR)</summary>
    CannotOpenIsDir = 1296,

    /// <summary>Cannot open database (full path)</summary>
    CannotOpenFullPath = 1552,

    /// <summary>Cannot open database (converted)</summary>
    CannotOpenConverted = 1808,

    /// <summary>Cannot open database (directory)</summary>
    CannotOpenDir = 2064,

    /// <summary>Cannot open database (symlink)</summary>
    CannotOpenSymlink = 2320,
}

/// <summary>
/// Flags controlling how a database connection is opened.
/// </summary>
[Flags]
public enum SQLiteOpenFlags
{
    /// <summary>
    /// Open the database in read-only mode.
    /// </summary>
    ReadOnly = 0x00000001,

    /// <summary>
    /// Open the database for reading and writing.
    /// </summary>
    ReadWrite = 0x00000002,

    /// <summary>
    /// Create the database if it does not exist.
    /// </summary>
    Create = 0x00000004,

    /// <summary>
    /// Interpret the filename as a URI.
    /// </summary>
    Uri = 0x00000040,

    /// <summary>
    /// Open an in-memory database.
    /// </summary>
    Memory = 0x00000080,

    /// <summary>
    /// Disable mutex (not thread-safe).
    /// </summary>
    NoMutex = 0x00008000,

    /// <summary>
    /// Enable full mutex (thread-safe, default).
    /// </summary>
    FullMutex = 0x00010000,

    /// <summary>
    /// Enable shared cache.
    /// </summary>
    SharedCache = 0x00020000,

    /// <summary>
    /// Disable shared cache (default).
    /// </summary>
    PrivateCache = 0x00040000,

    /// <summary>
    /// File protection: complete protection.
    /// </summary>
    ProtectionComplete = 0x00100000,

    /// <summary>
    /// File protection: complete unless open.
    /// </summary>
    ProtectionCompleteUnlessOpen = 0x00200000,

    /// <summary>
    /// File protection: complete until first user authentication.
    /// </summary>
    ProtectionCompleteUntilFirstUserAuthentication = 0x00300000,

    /// <summary>
    /// File protection: none.
    /// </summary>
    ProtectionNone = 0x00400000,
}

/// <summary>
/// Flags controlling table creation behavior.
/// </summary>
[Flags]
public enum CreateFlags
{
    /// <summary>
    /// Default creation options.
    /// </summary>
    None = 0x000,

    /// <summary>
    /// Create a primary key index for a property called 'Id' (case-insensitive).
    /// </summary>
    ImplicitPK = 0x001,

    /// <summary>
    /// Create indices for properties ending in 'Id' (case-insensitive).
    /// </summary>
    ImplicitIndex = 0x002,

    /// <summary>
    /// Both ImplicitPK and ImplicitIndex.
    /// </summary>
    AllImplicit = ImplicitPK | ImplicitIndex,

    /// <summary>
    /// Force the primary key property to be auto-incrementing.
    /// </summary>
    AutoIncPK = 0x004,

    /// <summary>
    /// Create virtual table using FTS3.
    /// </summary>
    FullTextSearch3 = 0x100,

    /// <summary>
    /// Create virtual table using FTS4.
    /// </summary>
    FullTextSearch4 = 0x200,

    /// <summary>
    /// Create virtual table using FTS5.
    /// </summary>
    FullTextSearch5 = 0x400,
}

/// <summary>
/// Result of a CreateTable operation.
/// </summary>
public enum CreateTableResult
{
    /// <summary>
    /// The table was created.
    /// </summary>
    Created,

    /// <summary>
    /// The table already existed and was migrated.
    /// </summary>
    Migrated,
}

/// <summary>
/// Action that triggered a table change notification.
/// </summary>
public enum NotifyTableChangedAction
{
    /// <summary>
    /// A row was inserted.
    /// </summary>
    Insert,

    /// <summary>
    /// A row was updated.
    /// </summary>
    Update,

    /// <summary>
    /// A row was deleted.
    /// </summary>
    Delete,
}

/// <summary>
/// Method used for mapping columns to properties.
/// </summary>
public enum MapMethod
{
    /// <summary>
    /// Map by column name.
    /// </summary>
    ByName,

    /// <summary>
    /// Map by column position (for tuples).
    /// </summary>
    ByPosition,
}

/// <summary>
/// Conflict resolution algorithm for INSERT/UPDATE.
/// </summary>
public enum ConflictResolution
{
    /// <summary>
    /// Abort the transaction (default).
    /// </summary>
    Abort,

    /// <summary>
    /// Ignore the constraint violation.
    /// </summary>
    Ignore,

    /// <summary>
    /// Replace the existing row.
    /// </summary>
    Replace,

    /// <summary>
    /// Rollback the transaction.
    /// </summary>
    Rollback,

    /// <summary>
    /// Fail the operation.
    /// </summary>
    Fail,
}
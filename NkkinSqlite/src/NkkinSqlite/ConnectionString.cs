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
using System.Globalization;

namespace NkkinSqlite;

/// <summary>
/// Represents a parsed connection string for SQLite.
/// </summary>
public sealed class SQLiteConnectionString
{
    private const string DefaultDateTimeFormat = "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff";

    /// <summary>
    /// Gets a unique key for this connection string (used for connection pooling).
    /// </summary>
    public string UniqueKey { get; }

    /// <summary>
    /// Gets the database file path.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Gets whether to store DateTime as ticks (true) or strings (false).
    /// </summary>
    public bool StoreDateTimeAsTicks { get; }

    /// <summary>
    /// Gets whether to store TimeSpan as ticks (true) or strings (false).
    /// </summary>
    public bool StoreTimeSpanAsTicks { get; }

    /// <summary>
    /// Gets the DateTime string format (used when StoreDateTimeAsTicks is false).
    /// </summary>
    public string DateTimeStringFormat { get; }

    /// <summary>
    /// Gets the DateTimeStyles to use when parsing DateTime strings.
    /// </summary>
    public DateTimeStyles DateTimeStyle { get; }

    /// <summary>
    /// Gets the encryption key (string or byte[]).
    /// </summary>
    public object? Key { get; }

    /// <summary>
    /// Gets the action to execute before setting the encryption key.
    /// </summary>
    public Action<SQLiteConnection>? PreKeyAction { get; }

    /// <summary>
    /// Gets the action to execute after setting the encryption key.
    /// </summary>
    public Action<SQLiteConnection>? PostKeyAction { get; }

    /// <summary>
    /// Gets the SQLite open flags.
    /// </summary>
    public SQLiteOpenFlags OpenFlags { get; }

    /// <summary>
    /// Gets the VFS name to use.
    /// </summary>
    public string? VfsName { get; }

    /// <summary>
    /// Initializes a new instance with minimal parameters.
    /// </summary>
    /// <param name="databasePath">The database file path.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    public SQLiteConnectionString(string databasePath, bool storeDateTimeAsTicks = true)
        : this(databasePath, SQLiteOpenFlags.Create | SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks)
    {
    }

    /// <summary>
    /// Initializes a new instance with encryption support.
    /// </summary>
    /// <param name="databasePath">The database file path.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    /// <param name="key">The encryption key (string or byte[]).</param>
    /// <param name="preKeyAction">Action before setting key.</param>
    /// <param name="postKeyAction">Action after setting key.</param>
    /// <param name="vfsName">The VFS name.</param>
    public SQLiteConnectionString(
        string databasePath,
        bool storeDateTimeAsTicks = true,
        object? key = null,
        Action<SQLiteConnection>? preKeyAction = null,
        Action<SQLiteConnection>? postKeyAction = null,
        string? vfsName = null)
        : this(databasePath, SQLiteOpenFlags.Create | SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks, key, preKeyAction, postKeyAction, vfsName)
    {
    }

    /// <summary>
    /// Initializes a new instance with all parameters.
    /// </summary>
    /// <param name="databasePath">The database file path.</param>
    /// <param name="openFlags">The SQLite open flags.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    /// <param name="key">The encryption key (string or byte[]).</param>
    /// <param name="preKeyAction">Action before setting key.</param>
    /// <param name="postKeyAction">Action after setting key.</param>
    /// <param name="vfsName">The VFS name.</param>
    /// <param name="dateTimeStringFormat">The DateTime string format.</param>
    /// <param name="storeTimeSpanAsTicks">Whether to store TimeSpan as ticks.</param>
    public SQLiteConnectionString(
        string databasePath,
        SQLiteOpenFlags openFlags,
        bool storeDateTimeAsTicks = true,
        object? key = null,
        Action<SQLiteConnection>? preKeyAction = null,
        Action<SQLiteConnection>? postKeyAction = null,
        string? vfsName = null,
        string dateTimeStringFormat = DefaultDateTimeFormat,
        bool storeTimeSpanAsTicks = true)
    {
        if (databasePath is null)
            throw new ArgumentNullException(nameof(databasePath));

        if (key is not null && key is not string and not byte[])
            throw new ArgumentException("Encryption keys must be strings or byte arrays", nameof(key));

        if (key is byte[] keyBytes && keyBytes.Length != 32 && keyBytes.Length != 48)
            throw new ArgumentException("Key must be 32 bytes (256-bit) or 48 bytes (384-bit)", nameof(key));

        DatabasePath = databasePath;
        OpenFlags = openFlags;
        StoreDateTimeAsTicks = storeDateTimeAsTicks;
        StoreTimeSpanAsTicks = storeTimeSpanAsTicks;
        DateTimeStringFormat = dateTimeStringFormat;
        DateTimeStyle = string.Equals(dateTimeStringFormat, "o", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dateTimeStringFormat, "r", StringComparison.OrdinalIgnoreCase)
            ? DateTimeStyles.RoundtripKind
            : DateTimeStyles.None;
        Key = key;
        PreKeyAction = preKeyAction;
        PostKeyAction = postKeyAction;
        VfsName = vfsName;

        UniqueKey = $"{databasePath}_{(uint)openFlags:X8}";
    }

    /// <summary>
    /// Parses a connection string in the format "key=value;key=value".
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    /// <returns>A new SQLiteConnectionString instance.</returns>
    public static SQLiteConnectionString Parse(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("Connection string cannot be empty", nameof(connectionString));

        var builder = new SQLiteConnectionStringBuilder();
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            var eqIndex = part.IndexOf('=');
            if (eqIndex <= 0)
                continue;

            var key = part[..eqIndex].Trim();
            var value = part[(eqIndex + 1)..].Trim();

            builder.SetValue(key, value);
        }

        return builder.Build();
    }

    /// <summary>
    /// Tries to parse a connection string.
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    /// <param name="result">The parsed connection string.</param>
    /// <returns>True if parsing succeeded.</returns>
    public static bool TryParse(string? connectionString, out SQLiteConnectionString? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(connectionString))
            return false;

        try
        {
            result = Parse(connectionString);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class SQLiteConnectionStringBuilder
    {
        private string? _databasePath;
        private SQLiteOpenFlags _openFlags = SQLiteOpenFlags.Create | SQLiteOpenFlags.ReadWrite;
        private bool _storeDateTimeAsTicks = true;
        private bool _storeTimeSpanAsTicks = true;
        private string _dateTimeStringFormat = DefaultDateTimeFormat;
        private object? _key;
        private string? _vfsName;

        public void SetValue(string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "data source":
                case "datasource":
                case "database":
                case "filename":
                    _databasePath = value;
                    break;
                case "readonly":
                    if (bool.TryParse(value, out var ro) && ro)
                        _openFlags |= SQLiteOpenFlags.ReadOnly;
                    else
                        _openFlags &= ~SQLiteOpenFlags.ReadOnly;
                    break;
                case "create":
                    if (bool.TryParse(value, out var cr) && cr)
                        _openFlags |= SQLiteOpenFlags.Create;
                    else
                        _openFlags &= ~SQLiteOpenFlags.Create;
                    break;
                case "uri":
                    if (bool.TryParse(value, out var uri) && uri)
                        _openFlags |= SQLiteOpenFlags.Uri;
                    break;
                case "memory":
                    if (bool.TryParse(value, out var mem) && mem)
                        _openFlags |= SQLiteOpenFlags.Memory;
                    break;
                case "nomutex":
                    if (bool.TryParse(value, out var nm) && nm)
                        _openFlags |= SQLiteOpenFlags.NoMutex;
                    break;
                case "fullmutex":
                    if (bool.TryParse(value, out var fm) && fm)
                        _openFlags |= SQLiteOpenFlags.FullMutex;
                    break;
                case "sharedcache":
                    if (bool.TryParse(value, out var sc) && sc)
                        _openFlags |= SQLiteOpenFlags.SharedCache;
                    break;
                case "privatecache":
                    if (bool.TryParse(value, out var pc) && pc)
                        _openFlags |= SQLiteOpenFlags.PrivateCache;
                    break;
                case "datetimeasticks":
                case "store datetime as ticks":
                    _storeDateTimeAsTicks = bool.Parse(value);
                    break;
                case "timespanasticks":
                case "store timespan as ticks":
                    _storeTimeSpanAsTicks = bool.Parse(value);
                    break;
                case "datetimeformat":
                case "datetimeformatstring":
                    _dateTimeStringFormat = value;
                    break;
                case "key":
                case "password":
                    _key = value;
                    break;
                case "vfs":
                case "vfsname":
                    _vfsName = value;
                    break;
                default:
                    // Ignore unknown keys for forward compatibility
                    break;
            }
        }

        public SQLiteConnectionString Build()
        {
            if (_databasePath is null)
                throw new InvalidOperationException("Database path (Data Source) is required");

            return new SQLiteConnectionString(
                _databasePath,
                _openFlags,
                _storeDateTimeAsTicks,
                _key,
                null,
                null,
                _vfsName,
                _dateTimeStringFormat,
                _storeTimeSpanAsTicks);
        }
    }
}
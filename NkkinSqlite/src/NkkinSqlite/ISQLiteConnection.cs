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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace NkkinSqlite;

/// <summary>
/// Interface for SQLite database connections providing a clean abstraction for testing and mocking.
/// </summary>
public interface ISQLiteConnection : IDisposable
{
    /// <summary>
    /// Gets the native SQLite database handle.
    /// </summary>
    sqlite3 Handle { get; }

    /// <summary>
    /// Gets the database file path.
    /// </summary>
    string DatabasePath { get; }

    /// <summary>
    /// Gets the SQLite library version number.
    /// </summary>
    int LibVersionNumber { get; }

    /// <summary>
    /// Gets or sets whether to trace query execution times.
    /// </summary>
    bool TimeExecution { get; set; }

    /// <summary>
    /// Gets or sets whether to trace queries.
    /// </summary>
    bool Trace { get; set; }

    /// <summary>
    /// Gets or sets the trace delegate.
    /// </summary>
    Action<string>? Tracer { get; set; }

    /// <summary>
    /// Gets whether DateTime values are stored as ticks.
    /// </summary>
    bool StoreDateTimeAsTicks { get; }

    /// <summary>
    /// Gets whether TimeSpan values are stored as ticks.
    /// </summary>
    bool StoreTimeSpanAsTicks { get; }

    /// <summary>
    /// Gets the DateTime string format.
    /// </summary>
    string DateTimeStringFormat { get; }

    /// <summary>
    /// Gets the DateTimeStyles for parsing.
    /// </summary>
    DateTimeStyles DateTimeStyle { get; }

    /// <summary>
    /// Gets or sets the busy timeout.
    /// </summary>
    TimeSpan BusyTimeout { get; set; }

    /// <summary>
    /// Gets whether a transaction is in progress.
    /// </summary>
    bool IsInTransaction { get; }

    /// <summary>
    /// Gets all table mappings known to this connection.
    /// </summary>
    IEnumerable<TableMapping> TableMappings { get; }

    /// <summary>
    /// Event raised when a table changes.
    /// </summary>
    event EventHandler<NotifyTableChangedEventArgs>? TableChanged;

    /// <summary>
    /// Enables write-ahead logging for better concurrency.
    /// </summary>
    void EnableWriteAheadLogging();

    /// <summary>
    /// Sets the encryption key for the database.
    /// </summary>
    void SetKey(string key);

    /// <summary>
    /// Sets the encryption key for the database (binary key).
    /// </summary>
    void SetKey(byte[] key);

    /// <summary>
    /// Changes the encryption key.
    /// </summary>
    void ReKey(string key);

    /// <summary>
    /// Changes the encryption key (binary).
    /// </summary>
    void ReKey(byte[] key);

    /// <summary>
    /// Enables or disables extension loading.
    /// </summary>
    void EnableLoadExtension(bool enabled);

    /// <summary>
    /// Creates a new command for this connection.
    /// </summary>
    SQLiteCommand CreateCommand(string commandText, params object?[] parameters);

    /// <summary>
    /// Creates a new command with named parameters.
    /// </summary>
    SQLiteCommand CreateCommand(string commandText, Dictionary<string, object?> parameters);

    /// <summary>
    /// Executes a non-query command.
    /// </summary>
    int Execute(string query, params object?[] args);

    /// <summary>
    /// Executes a query and returns a scalar value.
    /// </summary>
    T ExecuteScalar<T>(string query, params object?[] args);

    /// <summary>
    /// Executes a query and returns a list of objects.
    /// </summary>
    List<T> Query<T>(string query, params object?[] args) where T : new();

    /// <summary>
    /// Executes a query with a specific mapping.
    /// </summary>
    List<object> Query(TableMapping mapping, string query, params object?[] args);

    /// <summary>
    /// Executes a query and returns scalar values.
    /// </summary>
    List<T> QueryScalars<T>(string query, params object?[] args);

    /// <summary>
    /// Executes a deferred query (enumerable).
    /// </summary>
    IEnumerable<T> DeferredQuery<T>(string query, params object?[] args) where T : new();

    /// <summary>
    /// Executes a deferred query with a specific mapping.
    /// </summary>
    IEnumerable<object> DeferredQuery(TableMapping mapping, string query, params object?[] args);

    /// <summary>
    /// Gets a table query for the given type.
    /// </summary>
    TableQuery<T> Table<T>() where T : new();

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    TableMapping GetMapping(Type type, CreateFlags createFlags = CreateFlags.None);

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    TableMapping GetMapping<T>(CreateFlags createFlags = CreateFlags.None) where T : new();

    /// <summary>
    /// Creates a table for the given type.
    /// </summary>
    CreateTableResult CreateTable<T>(CreateFlags createFlags = CreateFlags.None) where T : new();

    /// <summary>
    /// Creates a table for the given type.
    /// </summary>
    CreateTableResult CreateTable(Type type, CreateFlags createFlags = CreateFlags.None);

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    CreateTablesResult CreateTables(CreateFlags createFlags = CreateFlags.None, params Type[] types);

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    CreateTablesResult CreateTables<T1, T2>(CreateFlags createFlags = CreateFlags.None)
        where T1 : new()
        where T2 : new();

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    CreateTablesResult CreateTables<T1, T2, T3>(CreateFlags createFlags = CreateFlags.None)
        where T1 : new()
        where T2 : new()
        where T3 : new();

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    CreateTablesResult CreateTables<T1, T2, T3, T4>(CreateFlags createFlags = CreateFlags.None)
        where T1 : new()
        where T2 : new()
        where T3 : new()
        where T4 : new();

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    CreateTablesResult CreateTables<T1, T2, T3, T4, T5>(CreateFlags createFlags = CreateFlags.None)
        where T1 : new()
        where T2 : new()
        where T3 : new()
        where T4 : new()
        where T5 : new();

    /// <summary>
    /// Gets table info from the database.
    /// </summary>
    List<ColumnInfo> GetTableInfo(string tableName);

    /// <summary>
    /// Creates an index.
    /// </summary>
    int CreateIndex(string indexName, string tableName, string[] columnNames, bool unique = false);

    /// <summary>
    /// Creates an index.
    /// </summary>
    int CreateIndex(string indexName, string tableName, string columnName, bool unique = false);

    /// <summary>
    /// Creates an index.
    /// </summary>
    int CreateIndex(string tableName, string columnName, bool unique = false);

    /// <summary>
    /// Creates an index.
    /// </summary>
    int CreateIndex(string tableName, string[] columnNames, bool unique = false);

    /// <summary>
    /// Creates an index from a property expression.
    /// </summary>
    int CreateIndex<T>(Expression<Func<T, object>> property, bool unique = false) where T : new();

    /// <summary>
    /// Drops a table.
    /// </summary>
    int DropTable<T>() where T : new();

    /// <summary>
    /// Drops a table.
    /// </summary>
    int DropTable(TableMapping mapping);

    /// <summary>
    /// Inserts an object.
    /// </summary>
    int Insert(object obj);

    /// <summary>
    /// Inserts an object with extra SQL (e.g., "OR REPLACE").
    /// </summary>
    int Insert(object obj, string extra);

    /// <summary>
    /// Inserts an object with explicit type.
    /// </summary>
    int Insert(object obj, Type objType);

    /// <summary>
    /// Inserts an object with extra SQL and explicit type.
    /// </summary>
    int Insert(object obj, string extra, Type objType);

    /// <summary>
    /// Inserts or replaces an object.
    /// </summary>
    int InsertOrReplace(object obj);

    /// <summary>
    /// Inserts or replaces an object with explicit type.
    /// </summary>
    int InsertOrReplace(object obj, Type objType);

    /// <summary>
    /// Updates an object.
    /// </summary>
    int Update(object obj);

    /// <summary>
    /// Updates an object with explicit type.
    /// </summary>
    int Update(object obj, Type objType);

    /// <summary>
    /// Deletes an object by primary key.
    /// </summary>
    int Delete(object obj);

    /// <summary>
    /// Deletes an object by primary key value.
    /// </summary>
    int Delete<T>(object primaryKey) where T : new();

    /// <summary>
    /// Deletes an object by primary key value with explicit mapping.
    /// </summary>
    int Delete(object primaryKey, TableMapping mapping);

    /// <summary>
    /// Deletes all objects of a type.
    /// </summary>
    int DeleteAll<T>() where T : new();

    /// <summary>
    /// Deletes all objects of a type with explicit mapping.
    /// </summary>
    int DeleteAll(TableMapping mapping);

    /// <summary>
    /// Gets an object by primary key (throws if not found).
    /// </summary>
    T Get<T>(object pk) where T : new();

    /// <summary>
    /// Gets an object by primary key with explicit mapping (throws if not found).
    /// </summary>
    object Get(object pk, TableMapping mapping);

    /// <summary>
    /// Gets an object by predicate (throws if not found).
    /// </summary>
    T Get<T>(Expression<Func<T, bool>> predicate) where T : new();

    /// <summary>
    /// Finds an object by primary key (returns null if not found).
    /// </summary>
    T? Find<T>(object pk) where T : new();

    /// <summary>
    /// Finds an object by primary key with explicit mapping (returns null if not found).
    /// </summary>
    object? Find(object pk, TableMapping mapping);

    /// <summary>
    /// Finds an object by predicate (returns null if not found).
    /// </summary>
    T? Find<T>(Expression<Func<T, bool>> predicate) where T : new();

    /// <summary>
    /// Finds an object by custom query (returns null if not found).
    /// </summary>
    T? FindWithQuery<T>(string query, params object?[] args) where T : new();

    /// <summary>
    /// Finds an object by custom query with explicit mapping (returns null if not found).
    /// </summary>
    object? FindWithQuery(TableMapping mapping, string query, params object?[] args);

    /// <summary>
    /// Begins a transaction.
    /// </summary>
    void BeginTransaction();

    /// <summary>
    /// Commits the current transaction.
    /// </summary>
    void Commit();

    /// <summary>
    /// Rolls back the current transaction.
    /// </summary>
    void Rollback();

    /// <summary>
    /// Rolls back to a savepoint.
    /// </summary>
    void RollbackTo(string? savepoint);

    /// <summary>
    /// Creates a savepoint.
    /// </summary>
    string SaveTransactionPoint();

    /// <summary>
    /// Releases a savepoint.
    /// </summary>
    void Release(string savepoint);

    /// <summary>
    /// Executes an action within a transaction.
    /// </summary>
    void RunInTransaction(Action action);

    /// <summary>
    /// Executes an action within a transaction (async-compatible).
    /// </summary>
    T RunInTransaction<T>(Func<T> func);

    /// <summary>
    /// Backs up the database to a file.
    /// </summary>
    void Backup(string destinationPath, string databaseName = "main");

    /// <summary>
    /// Closes the connection.
    /// </summary>
    void Close();
}
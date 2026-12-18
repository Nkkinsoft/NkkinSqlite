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

using System.Collections;
using System.Text;

namespace NkkinSqlite;

// Multi-row INSERT for InsertAll / InsertOrReplaceAll.
//
// SQLite pays a fixed cost per statement execution (VDBE start/finish, the statement journal, and for AUTOINCREMENT
// tables an update of sqlite_sequence). Inserting up to 50 rows per statement spreads that cost: 1,000 rows go from
// ~880 µs to ~350 µs in the benchmark.
//
// Batching only runs where it cannot change results:
//  * inside a transaction (InsertAll's default), so a failed batch rolls back exactly like failed single rows;
//  * plain INSERT, or INSERT OR REPLACE on tables without an auto-increment key (OR IGNORE and other conflict clauses can
//    skip rows, which would break the row-id arithmetic below);
//  * for auto-increment keys, only on AUTOINCREMENT tables without triggers. Rows of one INSERT then receive
//    consecutive rowids, so each object's id is last_insert_rowid() - (n - 1 - k). The check is cached per schema version.
// On any SQLite error the batch (already rolled back by SQLite) is replayed row by row, so the error and the partial
// progress are the same as without batching.
//
// UpdateAll uses UPDATE … FROM (VALUES …) joined on the primary key (SQLite 3.33+), up to 50 rows per statement.
// UPDATE FROM applies only one of several matches for a repeated key. Without repeats every existing key changes
// exactly one row, so keys are only examined when fewer rows changed than were sent; a batch that does repeat a key is
// then replayed row by row in order (last write wins, as before).
public sealed partial class SQLiteConnection
{
    private const int MaxBatchRows = 50;
    private const int MaxBatchParameters = 999; // the lowest SQLITE_MAX_VARIABLE_NUMBER any build uses

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(TableMapping Mapping, string Extra, int Rows), string> _batchInsertSql = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TableMapping, (int SchemaVersion, bool Consecutive)> _rowIdCheck = new();

    private int InsertAllCore(IEnumerable objects, string extra, Type? objType, bool runInTransaction)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var count = 0;

        void Body()
        {
            if (!IsInTransaction || Trace || TimeExecution)
            {
                // Autocommit (runInTransaction: false outside a transaction) keeps per-row semantics.
                foreach (var obj in objects)
                {
                    if (obj != null)
                        count += Insert(obj, extra, objType ?? obj.GetType());
                }
                return;
            }

            var batch = new List<object>(MaxBatchRows);
            Type? batchType = null;
            foreach (var obj in objects)
            {
                if (obj == null)
                    continue;
                var type = objType ?? obj.GetType();
                if (type != batchType || batch.Count == MaxBatchRows)
                {
                    if (batch.Count > 0)
                        count += InsertBatch(batchType!, extra, batch);
                    batch.Clear();
                    batchType = type;
                }
                batch.Add(obj);
            }
            if (batch.Count > 0)
                count += InsertBatch(batchType!, extra, batch);
        }

        if (runInTransaction)
            RunInTransaction(Body);
        else
            Body();
        return count;
    }

    /// <summary>Updates all objects by primary key, by default inside one transaction.</summary>
    /// <returns>The number of rows updated.</returns>
    public int UpdateAll(IEnumerable objects, bool runInTransaction = true)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var count = 0;

        void Body()
        {
            if (!IsInTransaction || Trace || TimeExecution)
            {
                foreach (var obj in objects)
                {
                    if (obj != null)
                        count += Update(obj, obj.GetType());
                }
                return;
            }

            var batch = new List<object>(MaxBatchRows);
            Type? batchType = null;
            foreach (var obj in objects)
            {
                if (obj == null)
                    continue;
                var type = obj.GetType();
                if (type != batchType || batch.Count == MaxBatchRows)
                {
                    if (batch.Count > 0)
                        count += UpdateBatch(batchType!, batch);
                    batch.Clear();
                    batchType = type;
                }
                batch.Add(obj);
            }
            if (batch.Count > 0)
                count += UpdateBatch(batchType!, batch);
        }

        if (runInTransaction)
            RunInTransaction(Body);
        else
            Body();
        return count;
    }

    private int UpdateBatch(Type objType, List<object> items)
    {
        var mapping = GetMapping(objType);
        var pk = mapping.PK;
        if (items.Count == 1 || pk == null)
            return UpdateEach(items, 0, items.Count, objType);

        var (_, columns) = GetUpdateSql(mapping, pk);
        var perRow = columns.Length + 1;
        if (columns.Length == 0 || columns.Contains(pk))
            return UpdateEach(items, 0, items.Count, objType);

        var plan = InsertPlan.GetForUpdate(mapping, columns, pk, this);
        var maxRows = Math.Clamp(MaxBatchParameters / perRow, 1, MaxBatchRows);
        var count = 0;
        var start = 0;
        while (start < items.Count)
        {
            var remaining = items.Count - start;
            var rows = remaining >= maxRows ? maxRows : 1 << (31 - int.LeadingZeroCount(remaining));
            if (rows == 1)
            {
                count += Update(items[start], objType);
                start++;
                continue;
            }

            var statement = AcquireStatement(GetBatchUpdateSql(mapping, columns, pk, rows));
            var failed = false;
            int changes = 0;
            try
            {
                statement.HasBindings = true;
                for (var k = 0; k < rows; k++)
                {
                    var obj = items[start + k];
                    var baseIndex = k * perRow;
                    if (plan != null)
                    {
                        plan.Bind(obj, statement, this, baseIndex);
                    }
                    else
                    {
                        for (var c = 0; c < columns.Length; c++)
                            BindValue(statement, baseIndex + c + 1, columns[c].GetValue(obj));
                        BindValue(statement, baseIndex + perRow, pk.GetValue(obj));
                    }
                }
                var result = Step(statement);
                if (result == RawApi.SQLITE_DONE)
                    changes = Changes();
                else
                    failed = true;
            }
            finally
            {
                ReleaseStatement(statement);
            }

            if (failed)
            {
                count += UpdateEach(items, start, rows, objType); // exact error, same partial progress
            }
            else if (changes < rows && HasDuplicateKeys(items, start, rows, pk))
            {
                // UPDATE FROM applied one arbitrary match per repeated key. Replaying the batch in order restores
                // last-write-wins (every row of the batch is written again, so the batch's effect is discarded).
                count += UpdateEach(items, start, rows, objType);
            }
            else
            {
                count += changes;
                if (TableChanged != null)
                {
                    for (var k = 0; k < changes; k++)
                        OnTableChanged(mapping, NotifyTableChangedAction.Update);
                }
            }
            start += rows;
        }
        return count;
    }

    private static bool HasDuplicateKeys(List<object> items, int start, int count, TableMapping.Column pk)
    {
        var keys = new HashSet<object?>(count);
        for (var i = start; i < start + count; i++)
        {
            if (!keys.Add(pk.GetValue(items[i])))
                return true;
        }
        return false;
    }

    private int UpdateEach(List<object> items, int start, int count, Type objType)
    {
        var total = 0;
        for (var i = start; i < start + count; i++)
            total += Update(items[i], objType);
        return total;
    }

    private string GetBatchUpdateSql(TableMapping mapping, TableMapping.Column[] columns, TableMapping.Column pk, int rows)
    {
        var key = (mapping, "\u0001update", rows);
        if (_batchInsertSql.TryGetValue(key, out var sql))
            return sql;

        static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var table = Quote(mapping.TableName);
        var sb = new StringBuilder(96 + rows * (columns.Length * 2 + 5));
        sb.Append("update ").Append(table).Append(" set ");
        for (var c = 0; c < columns.Length; c++)
        {
            if (c > 0)
                sb.Append(", ");
            sb.Append(Quote(columns[c].Name)).Append(" = v.column").Append(c + 1);
        }
        sb.Append(" from (values ");
        for (var r = 0; r < rows; r++)
        {
            sb.Append(r == 0 ? "(" : ",(");
            for (var c = 0; c <= columns.Length; c++)
                sb.Append(c == 0 ? "?" : ",?");
            sb.Append(')');
        }
        sb.Append(") as v where ").Append(table).Append('.').Append(Quote(pk.Name)).Append(" = v.column").Append(columns.Length + 1);
        sql = sb.ToString();
        _batchInsertSql[key] = sql;
        return sql;
    }

    /// <summary>Inserts a run of objects of one type, as multi-row statements where that is safe.</summary>
    private int InsertBatch(Type objType, string extra, List<object> items)
    {
        if (items.Count == 1)
            return Insert(items[0], extra, objType);

        var createFlags = _tableCreateFlags.TryGetValue(objType, out var flags) ? flags : CreateFlags.None;
        var mapping = GetMapping(objType, createFlags);
        var replacing = string.Equals(extra, "OR REPLACE", StringComparison.OrdinalIgnoreCase);
        var autoInc = mapping.AutoPk is { IsAutoInc: true };
        var columns = replacing ? mapping.InsertOrReplaceColumns : mapping.InsertColumns;

        var batchable = (extra.Length == 0 || (replacing && !autoInc)) && columns.Length > 0 &&
                        (!autoInc || RowIdsAreConsecutive(mapping));
        if (!batchable)
            return InsertEach(items, 0, items.Count, extra, objType);

        var plan = InsertPlan.Get(mapping, replacing, this);
        var maxRows = Math.Clamp(MaxBatchParameters / columns.Length, 1, MaxBatchRows);
        var count = 0;
        var start = 0;
        while (start < items.Count)
        {
            var remaining = items.Count - start;
            // Full batches, then power-of-two tails, so at most a handful of statement shapes are ever prepared.
            var rows = remaining >= maxRows ? maxRows : 1 << (31 - int.LeadingZeroCount(remaining));
            if (rows == 1)
            {
                count += Insert(items[start], extra, objType);
                start++;
                continue;
            }

            count += ExecuteInsertBatch(mapping, columns, plan, extra, objType, items, start, rows, autoInc);
            start += rows;
        }
        return count;
    }

    private int ExecuteInsertBatch(
        TableMapping mapping, System.Collections.Immutable.ImmutableArray<TableMapping.Column> columns, InsertPlan? plan,
        string extra, Type objType, List<object> items, int start, int rows, bool autoInc)
    {
        var autoGuid = mapping.PK is { IsAutoGuid: true } ? mapping.PK : null;
        for (var k = 0; k < rows; k++)
        {
            if (autoGuid != null && autoGuid.GetValue(items[start + k]) is Guid g && g == Guid.Empty)
                autoGuid.SetValue(items[start + k], Guid.NewGuid());
        }

        var statement = AcquireStatement(GetBatchInsertSql(mapping, columns, extra, rows));
        int changes;
        try
        {
            statement.HasBindings = true;
            for (var k = 0; k < rows; k++)
            {
                var obj = items[start + k];
                var baseIndex = k * columns.Length;
                if (plan != null)
                {
                    plan.Bind(obj, statement, this, baseIndex);
                }
                else
                {
                    for (var c = 0; c < columns.Length; c++)
                        BindValue(statement, baseIndex + c + 1, columns[c].GetValue(obj));
                }
            }

            var result = Step(statement);
            if (result != RawApi.SQLITE_DONE)
            {
                // SQLite rolled the statement back: replay row by row for the exact error (and same partial progress).
                ReleaseStatement(statement);
                statement = null!;
                return InsertEach(items, start, rows, extra, objType);
            }
            changes = Changes();
        }
        finally
        {
            if (statement != null)
                ReleaseStatement(statement);
        }

        if (autoInc)
        {
            var last = LastInsertRowId();
            for (var k = 0; k < rows; k++)
            {
                var id = last - (rows - 1 - k);
                if (plan?.SetRowId != null)
                    plan.SetRowId(items[start + k], id);
                else
                    mapping.SetAutoIncPK(items[start + k], id);
            }
        }

        if (TableChanged != null)
        {
            for (var k = 0; k < changes; k++)
                OnTableChanged(mapping, NotifyTableChangedAction.Insert);
        }
        return changes;
    }

    private int InsertEach(List<object> items, int start, int count, string extra, Type objType)
    {
        var total = 0;
        for (var i = start; i < start + count; i++)
            total += Insert(items[i], extra, objType);
        return total;
    }

    private string GetBatchInsertSql(TableMapping mapping, System.Collections.Immutable.ImmutableArray<TableMapping.Column> columns, string extra, int rows)
    {
        var key = (mapping, extra, rows);
        if (_batchInsertSql.TryGetValue(key, out var sql))
            return sql;

        var sb = new StringBuilder(64 + rows * (columns.Length * 2 + 3));
        sb.Append("insert ").Append(extra).Append(" into \"").Append(mapping.TableName.Replace("\"", "\"\"", StringComparison.Ordinal)).Append("\"(");
        for (var c = 0; c < columns.Length; c++)
        {
            if (c > 0)
                sb.Append(',');
            sb.Append('"').Append(columns[c].Name.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }
        sb.Append(") values ");
        for (var r = 0; r < rows; r++)
        {
            sb.Append(r == 0 ? "(" : ",(");
            for (var c = 0; c < columns.Length; c++)
                sb.Append(c == 0 ? "?" : ",?");
            sb.Append(')');
        }
        sql = sb.ToString();
        _batchInsertSql[key] = sql;
        return sql;
    }

    /// <summary>
    /// Whether one multi-row INSERT gives its rows consecutive rowids: true for AUTOINCREMENT tables without triggers
    /// (rowids then strictly increase and are never reused). Cached until the schema changes.
    /// </summary>
    private bool RowIdsAreConsecutive(TableMapping mapping)
    {
        var schemaVersion = ExecuteScalar<int>("PRAGMA schema_version");
        if (_rowIdCheck.TryGetValue(mapping, out var cached) && cached.SchemaVersion == schemaVersion)
            return cached.Consecutive;

        var sql = ExecuteScalar<string?>("SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = ?", mapping.TableName);
        var triggers = ExecuteScalar<int>("SELECT count(*) FROM sqlite_schema WHERE type = 'trigger' AND tbl_name = ?", mapping.TableName);
        var consecutive = sql != null && sql.Contains("autoincrement", StringComparison.OrdinalIgnoreCase) && triggers == 0;
        _rowIdCheck[mapping] = (schemaVersion, consecutive);
        return consecutive;
    }
}

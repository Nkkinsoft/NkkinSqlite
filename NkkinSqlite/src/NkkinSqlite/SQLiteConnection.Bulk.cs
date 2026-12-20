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

        if (runInTransaction)
            return RunInTransaction((Self: this, Objects: objects, Extra: extra, ObjType: objType), static s => s.Self.InsertAllBody(s.Objects, s.Extra, s.ObjType));

        return InsertAllBody(objects, extra, objType);
    }

    private int InsertAllBody(IEnumerable objects, string extra, Type? objType)
    {
        var count = 0;
        if (!IsInTransaction || Trace || TimeExecution)
        {
            // Autocommit (runInTransaction: false outside a transaction) keeps per-row semantics.
            foreach (var obj in objects)
            {
                if (obj != null)
                    count += Insert(obj, extra, objType ?? obj.GetType());
            }
            return count;
        }

        if (objects is IList list)
        {
            var n = list.Count;
            var i = 0;
            while (i < n)
            {
                var first = list[i];
                if (first == null)
                {
                    i++;
                    continue;
                }
                var runType = objType ?? first.GetType();
                var start = i++;
                while (i < n)
                {
                    var next = list[i];
                    if (next == null || (objType == null && next.GetType() != runType))
                        break;
                    i++;
                }
                count += InsertListRun(runType, extra, list, start, i - start);
            }
            return count;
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
                    count += InsertListRun(batchType!, extra, batch, 0, batch.Count);
                batch.Clear();
                batchType = type;
            }
            batch.Add(obj);
        }
        if (batch.Count > 0)
            count += InsertListRun(batchType!, extra, batch, 0, batch.Count);
        return count;
    }

    /// <summary>Updates all objects by primary key, by default inside one transaction.</summary>
    /// <returns>The number of rows updated.</returns>
    public int UpdateAll(IEnumerable objects, bool runInTransaction = true)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (runInTransaction)
            return RunInTransaction((Self: this, Objects: objects), static s => s.Self.UpdateAllBody(s.Objects));

        return UpdateAllBody(objects);
    }

    private int UpdateAllBody(IEnumerable objects)
    {
        var count = 0;
        if (!IsInTransaction || Trace || TimeExecution)
        {
            foreach (var obj in objects)
            {
                if (obj != null)
                    count += Update(obj, obj.GetType());
            }
            return count;
        }

        if (objects is IList list)
        {
            var n = list.Count;
            var i = 0;
            while (i < n)
            {
                var first = list[i];
                if (first == null)
                {
                    i++;
                    continue;
                }
                var runType = first.GetType();
                var start = i++;
                while (i < n)
                {
                    var next = list[i];
                    if (next == null || next.GetType() != runType)
                        break;
                    i++;
                }
                count += UpdateListRun(runType, list, start, i - start);
            }
            return count;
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
                    count += UpdateListRun(batchType!, batch, 0, batch.Count);
                batch.Clear();
                batchType = type;
            }
            batch.Add(obj);
        }
        if (batch.Count > 0)
            count += UpdateListRun(batchType!, batch, 0, batch.Count);
        return count;
    }

    private int UpdateListRun(Type objType, IList items, int runStart, int runLength)
    {
        var mapping = GetMappingInternal(objType);
        var pk = mapping.PK;
        if (runLength == 1 || pk == null)
            return UpdateEach(items, runStart, runLength, objType);

        var (_, columns) = GetUpdateSql(mapping, pk);
        var perRow = columns.Length + 1;
        if (columns.Length == 0 || columns.Contains(pk))
            return UpdateEach(items, runStart, runLength, objType);

        var plan = InsertPlan.GetForUpdate(mapping, columns, pk, this);
        var maxRows = Math.Clamp(MaxBatchParameters / perRow, 1, MaxBatchRows);
        var count = 0;
        var pos = runStart;
        var end = runStart + runLength;

        if (end - pos >= maxRows && maxRows > 1)
        {
            var statement = AcquireStatement(GetBatchUpdateSql(mapping, columns, pk, maxRows));
            try
            {
                while (end - pos >= maxRows)
                {
                    statement.HasBindings = true;
                    BindUpdateRows(statement, mapping, columns, pk, plan, items, pos, maxRows, perRow);
                    var result = Step(statement);
                    if (result != RawApi.SQLITE_DONE)
                    {
                        ReleaseStatement(statement);
                        statement = null!;
                        count += UpdateEach(items, pos, maxRows, objType);
                        pos += maxRows;
                        if (end - pos >= maxRows)
                            statement = AcquireStatement(GetBatchUpdateSql(mapping, columns, pk, maxRows));
                        continue;
                    }

                    var changes = Changes();
                    if (changes < maxRows && HasDuplicateKeys(items, pos, maxRows, pk))
                    {
                        count += UpdateEach(items, pos, maxRows, objType);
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
                    pos += maxRows;
                    if (end - pos >= maxRows)
                        statement.Reset(clearBindings: false);
                }
            }
            finally
            {
                if (statement != null)
                    ReleaseStatement(statement);
            }
        }

        while (pos < end)
        {
            var remaining = end - pos;
            var rows = remaining >= maxRows ? maxRows : 1 << (31 - int.LeadingZeroCount(remaining));
            if (rows == 1)
            {
                count += Update(items[pos]!, objType);
                pos++;
                continue;
            }

            var statement = AcquireStatement(GetBatchUpdateSql(mapping, columns, pk, rows));
            var failed = false;
            var changes = 0;
            try
            {
                statement.HasBindings = true;
                BindUpdateRows(statement, mapping, columns, pk, plan, items, pos, rows, perRow);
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
                count += UpdateEach(items, pos, rows, objType);
            }
            else if (changes < rows && HasDuplicateKeys(items, pos, rows, pk))
            {
                count += UpdateEach(items, pos, rows, objType);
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
            pos += rows;
        }
        return count;
    }

    private void BindUpdateRows(PreparedStatement statement, TableMapping mapping, TableMapping.Column[] columns, TableMapping.Column pk, InsertPlan? plan, IList items, int start, int rows, int perRow)
    {
        for (var k = 0; k < rows; k++)
        {
            var obj = items[start + k]!;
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
    }

    private static bool HasDuplicateKeys(IList items, int start, int count, TableMapping.Column pk)
    {
        var keys = new HashSet<object?>(count);
        for (var i = start; i < start + count; i++)
        {
            if (!keys.Add(pk.GetValue(items[i]!)))
                return true;
        }
        return false;
    }

    private int UpdateEach(IList items, int start, int count, Type objType)
    {
        var total = 0;
        for (var i = start; i < start + count; i++)
            total += Update(items[i]!, objType);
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
    private int InsertListRun(Type objType, string extra, IList items, int runStart, int runLength)
    {
        if (runLength == 1)
            return Insert(items[runStart]!, extra, objType);

        var createFlags = _tableCreateFlags.TryGetValue(objType, out var flags) ? flags : CreateFlags.None;
        var mapping = GetMappingInternal(objType, createFlags);
        var replacing = string.Equals(extra, "OR REPLACE", StringComparison.OrdinalIgnoreCase);
        var autoInc = mapping.AutoPk is { IsAutoInc: true };
        var columns = replacing ? mapping.InsertOrReplaceColumns : mapping.InsertColumns;

        var batchable = (extra.Length == 0 || (replacing && !autoInc)) && columns.Length > 0 &&
                        (!autoInc || RowIdsAreConsecutive(mapping));
        if (!batchable)
            return InsertEach(items, runStart, runLength, extra, objType);

        var plan = InsertPlan.Get(mapping, replacing, this);
        var maxRows = Math.Clamp(MaxBatchParameters / columns.Length, 1, MaxBatchRows);
        var count = 0;
        var pos = runStart;
        var end = runStart + runLength;
        var autoGuid = mapping.PK is { IsAutoGuid: true } ? mapping.PK : null;

        if (end - pos >= maxRows && maxRows > 1)
        {
            var statement = AcquireStatement(GetBatchInsertSql(mapping, columns, extra, maxRows));
            try
            {
                while (end - pos >= maxRows)
                {
                    PrepareInsertChunk(statement, columns, plan, autoGuid, items, pos, maxRows);
                    var result = Step(statement);
                    if (result != RawApi.SQLITE_DONE)
                    {
                        ReleaseStatement(statement);
                        statement = null!;
                        count += InsertEach(items, pos, maxRows, extra, objType);
                        pos += maxRows;
                        if (end - pos >= maxRows)
                            statement = AcquireStatement(GetBatchInsertSql(mapping, columns, extra, maxRows));
                        continue;
                    }

                    count += FinishInsertChunk(mapping, plan, items, pos, maxRows, Changes(), autoInc);
                    pos += maxRows;
                    if (end - pos >= maxRows)
                        statement.Reset(clearBindings: false);
                }
            }
            finally
            {
                if (statement != null)
                    ReleaseStatement(statement);
            }
        }

        while (pos < end)
        {
            var remaining = end - pos;
            // Full batches, then power-of-two tails, so at most a handful of statement shapes are ever prepared.
            var rows = remaining >= maxRows ? maxRows : 1 << (31 - int.LeadingZeroCount(remaining));
            if (rows == 1)
            {
                count += Insert(items[pos]!, extra, objType);
                pos++;
                continue;
            }

            count += ExecuteInsertBatch(mapping, columns, plan, autoGuid, extra, objType, items, pos, rows, autoInc);
            pos += rows;
        }
        return count;
    }

    private void PrepareInsertChunk(
        PreparedStatement statement, System.Collections.Immutable.ImmutableArray<TableMapping.Column> columns,
        InsertPlan? plan, TableMapping.Column? autoGuid, IList items, int start, int rows)
    {
        if (autoGuid != null)
        {
            for (var k = 0; k < rows; k++)
            {
                var item = items[start + k]!;
                if (autoGuid.GetValue(item) is Guid g && g == Guid.Empty)
                    autoGuid.SetValue(item, Guid.NewGuid());
            }
        }

        statement.HasBindings = true;
        for (var k = 0; k < rows; k++)
        {
            var obj = items[start + k]!;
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
    }

    private int FinishInsertChunk(TableMapping mapping, InsertPlan? plan, IList items, int start, int rows, int changes, bool autoInc)
    {
        if (autoInc)
        {
            var last = LastInsertRowId();
            for (var k = 0; k < rows; k++)
            {
                var id = last - (rows - 1 - k);
                if (plan?.SetRowId != null)
                    plan.SetRowId(items[start + k]!, id);
                else
                    mapping.SetAutoIncPK(items[start + k]!, id);
            }
        }

        if (TableChanged != null)
        {
            for (var k = 0; k < changes; k++)
                OnTableChanged(mapping, NotifyTableChangedAction.Insert);
        }
        return changes;
    }

    private int ExecuteInsertBatch(
        TableMapping mapping, System.Collections.Immutable.ImmutableArray<TableMapping.Column> columns, InsertPlan? plan,
        TableMapping.Column? autoGuid, string extra, Type objType, IList items, int start, int rows, bool autoInc)
    {
        var statement = AcquireStatement(GetBatchInsertSql(mapping, columns, extra, rows));
        int changes;
        try
        {
            PrepareInsertChunk(statement, columns, plan, autoGuid, items, start, rows);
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

        return FinishInsertChunk(mapping, plan, items, start, rows, changes, autoInc);
    }

    private int InsertEach(IList items, int start, int count, string extra, Type objType)
    {
        var total = 0;
        for (var i = start; i < start + count; i++)
            total += Insert(items[i]!, extra, objType);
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

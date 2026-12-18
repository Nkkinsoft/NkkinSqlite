#if NKKINSOFT_RAW
global using NkkinSqlite.Native;
global using RawApi = NkkinSqlite.Native.OrmInterop;
global using sqlite3 = NkkinSqlite.Native.DatabaseHandle;
global using sqlite3_stmt = NkkinSqlite.Native.StatementHandle;
#else
global using SQLitePCL;
global using RawApi = SQLitePCL.raw;
#endif

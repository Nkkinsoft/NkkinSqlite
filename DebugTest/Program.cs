using System;
using System.IO;
using NkkinSqlite;

class Program
{
    static void Main()
    {
        // Clear cache first
        NkkinSqlite.TableMapping.ClearCache();
        
        var dbPath = Path.Combine(Path.GetTempPath(), $"debug_test_{Guid.NewGuid():N}.db");
        
        try 
        {
            using var conn = new SQLiteConnection(dbPath);
            conn.CreateTable<SimpleEntity>();

            var tableInfo = conn.GetTableInfo("SimpleEntity");
            Console.WriteLine("Table Info:");
            foreach (var c in tableInfo)
            {
                Console.WriteLine($"  {c.Name}: Type={c.Type}, NotNull={c.NotNull}, Pk={c.Pk}, DefaultValue={c.DefaultValue}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}

class SimpleEntity
{
    [NkkinSqlite.PrimaryKey, NkkinSqlite.AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Age { get; set; }
    public double Score { get; set; }
    public bool IsActive { get; set; }
}

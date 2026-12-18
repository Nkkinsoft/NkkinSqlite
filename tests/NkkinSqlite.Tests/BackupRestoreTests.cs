using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using NUnit.Framework.Constraints;

namespace NkkinSqlite.Tests;

[TestFixture]
public class BackupRestoreTests
{
	private class SimpleEntity
	{
		[PrimaryKey]
		[AutoIncrement]
		public int Id { get; set; }

		public string Name { get; set; } = string.Empty;

		public int Age { get; set; }

		public double Score { get; set; }

		public bool IsActive { get; set; }
	}

	private string _dbPath = null!;

	private string _backupPath = null!;

	private SQLiteConnection _conn = null!;

	[SetUp]
	public void SetUp()
	{
		_dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_backup_test_{Guid.NewGuid():N}.db");
		_backupPath = Path.Combine(Path.GetTempPath(), $"nkkin_backup_test_{Guid.NewGuid():N}.db");
		_conn = new SQLiteConnection(_dbPath);
	}

	[TearDown]
	public void TearDown()
	{
		_conn?.Dispose();
		if (File.Exists(_dbPath))
		{
			File.Delete(_dbPath);
		}
		if (File.Exists(_backupPath))
		{
			File.Delete(_backupPath);
		}
	}

	[Test]
	public void Backup_CreatesValidCopy()
	{
		_conn.CreateTable<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "Test1",
			Age = 1,
			Score = 10.0,
			IsActive = true
		});
		_conn.Insert(new SimpleEntity
		{
			Name = "Test2",
			Age = 2,
			Score = 20.0,
			IsActive = true
		});
		_conn.Insert(new SimpleEntity
		{
			Name = "Test3",
			Age = 3,
			Score = 30.0,
			IsActive = false
		});
		_conn.Backup(_backupPath);
		Assert.That(File.Exists(_backupPath), (IResolveConstraint)Is.True, default(NUnitString), "File.Exists(_backupPath)", "Is.True");
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(3), default(NUnitString), "count", "Is.EqualTo(3)");
		SimpleEntity simpleEntity = backupConn.Table<SimpleEntity>().First((SimpleEntity e) => e.Name == "Test2");
		Assert.That(simpleEntity.Age, (IResolveConstraint)Is.EqualTo(2), default(NUnitString), "entity.Age", "Is.EqualTo(2)");
		Assert.That(simpleEntity.Score, (IResolveConstraint)Is.EqualTo(20), default(NUnitString), "entity.Score", "Is.EqualTo(20)");
	}

	[Test]
	public void Backup_WithProgress_Callbacks()
	{
		_conn.CreateTable<SimpleEntity>();
		for (int i = 0; i < 100; i++)
		{
			_conn.Insert(new SimpleEntity
			{
				Name = $"Item {i}",
				Age = i,
				Score = i,
				IsActive = true
			});
		}
		int progressCalls = 0;
		int lastCopied = 0;
		int lastTotal = 0;
		_conn.Backup(_backupPath, "main", -1, (int copied, int total) =>
		{
			progressCalls++;
			lastCopied = copied;
			lastTotal = total;
		});
		Assert.That(progressCalls, (IResolveConstraint)Is.GreaterThan(0), default(NUnitString), "progressCalls", "Is.GreaterThan(0)");
		Assert.That(lastCopied, (IResolveConstraint)Is.EqualTo(lastTotal), default(NUnitString), "lastCopied", "Is.EqualTo(lastTotal)");
	}

	[Test]
	public void Backup_WithPageCount()
	{
		_conn.CreateTable<SimpleEntity>();
		for (int i = 0; i < 50; i++)
		{
			_conn.Insert(new SimpleEntity
			{
				Name = $"Item {i}",
				Age = i,
				Score = i,
				IsActive = true
			});
		}
		_conn.Backup(_backupPath, "main", 10);
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(50), default(NUnitString), "count", "Is.EqualTo(50)");
	}

	[Test]
	public void BackupToStream_CreatesValidStream()
	{
		_conn.CreateTable<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "StreamTest",
			Age = 5,
			Score = 50.0,
			IsActive = true
		});
		using MemoryStream stream = new MemoryStream();
		_conn.BackupToStream(stream);
		Assert.That(stream.Length, (IResolveConstraint)Is.GreaterThan(0), default(NUnitString), "stream.Length", "Is.GreaterThan(0)");
		stream.Position = 0L;
		string tempFile = Path.Combine(Path.GetTempPath(), $"stream_backup_{Guid.NewGuid():N}.db");
		try
		{
			using (var fileStream = File.Create(tempFile))
			    stream.CopyTo(fileStream);
			using SQLiteConnection restoreConn = new SQLiteConnection(tempFile);
			Assert.That(restoreConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(1), default(NUnitString), "count", "Is.EqualTo(1)");
		}
		finally
		{
			if (File.Exists(tempFile))
			{
				File.Delete(tempFile);
			}
		}
	}

	[Test]
	public void Restore_OverwritesDatabase()
	{
		_conn.CreateTable<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "Original",
			Age = 1,
			Score = 10.0,
			IsActive = true
		});
		_conn.Insert(new SimpleEntity
		{
			Name = "Original2",
			Age = 2,
			Score = 20.0,
			IsActive = true
		});
		_conn.Backup(_backupPath);
		_conn.DeleteAll<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "Modified",
			Age = 99,
			Score = 999.0,
			IsActive = true
		});
		Assert.That(_conn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(1), default(NUnitString), "countBeforeRestore", "Is.EqualTo(1)");
		_conn.Restore(_backupPath);
		using SQLiteConnection restoredConn = new SQLiteConnection(_dbPath);
		Assert.That(restoredConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(2), default(NUnitString), "countAfterRestore", "Is.EqualTo(2)");
		Assert.That(restoredConn.Table<SimpleEntity>().First((SimpleEntity e) => e.Name == "Original").Age, (IResolveConstraint)Is.EqualTo(1), default(NUnitString), "entity.Age", "Is.EqualTo(1)");
	}

	[Test]
	public void IncrementalBackup_FallsBackToFullBackup()
	{
		_conn.CreateTable<SimpleEntity>();
		for (int i = 0; i < 10; i++)
		{
			_conn.Insert(new SimpleEntity
			{
				Name = $"Item {i}",
				Age = i,
				Score = i,
				IsActive = true
			});
		}
		_conn.IncrementalBackup(_backupPath);
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(10), default(NUnitString), "count", "Is.EqualTo(10)");
	}

	[Test]
	public void VerifyBackup_ValidBackup_ReturnsTrue()
	{
		_conn.CreateTable<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "Test",
			Age = 1,
			Score = 1.0,
			IsActive = true
		});
		_conn.Backup(_backupPath);
		Assert.That(BackupExtensions.VerifyBackup(_backupPath), (IResolveConstraint)Is.True, default(NUnitString), "isValid", "Is.True");
	}

	[Test]
	public void VerifyBackup_NonExistentFile_ReturnsFalse()
	{
		Assert.That(BackupExtensions.VerifyBackup(Path.Combine(Path.GetTempPath(), "nonexistent.db")), (IResolveConstraint)Is.False, default(NUnitString), "isValid", "Is.False");
	}

	[Test]
	public void VerifyBackup_CorruptedFile_ReturnsFalse()
	{
		File.WriteAllText(_backupPath, "not a valid sqlite database");
		Assert.That(BackupExtensions.VerifyBackup(_backupPath), (IResolveConstraint)Is.False, default(NUnitString), "isValid", "Is.False");
	}

	[Test]
	public void OnlineBackup_UsesSmallPageCount()
	{
		_conn.CreateTable<SimpleEntity>();
		for (int i = 0; i < 50; i++)
		{
			_conn.Insert(new SimpleEntity
			{
				Name = $"Item {i}",
				Age = i,
				Score = i,
				IsActive = true
			});
		}
		_conn.OnlineBackup(_backupPath);
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(50), default(NUnitString), "count", "Is.EqualTo(50)");
	}

	[Test]
	public void GetBackupInfo_ReturnsValidInfo()
	{
		_conn.CreateTable<SimpleEntity>();
		_conn.Insert(new SimpleEntity
		{
			Name = "Test",
			Age = 1,
			Score = 1.0,
			IsActive = true
		});
		_conn.Backup(_backupPath);
		BackupInfo info = BackupExtensions.GetBackupInfo(_backupPath);
		Assert.That(info.FilePath, (IResolveConstraint)Is.EqualTo(_backupPath), default(NUnitString), "info.FilePath", "Is.EqualTo(_backupPath)");
		Assert.That(info.FileSize, (IResolveConstraint)Is.GreaterThan(0), default(NUnitString), "info.FileSize", "Is.GreaterThan(0)");
		Assert.That(info.PageCount, (IResolveConstraint)Is.GreaterThan(0), default(NUnitString), "info.PageCount", "Is.GreaterThan(0)");
		Assert.That(info.PageSize, (IResolveConstraint)Is.EqualTo(4096), default(NUnitString), "info.PageSize", "Is.EqualTo(4096)");
		Assert.That(info.IsValid, (IResolveConstraint)Is.True, default(NUnitString), "info.IsValid", "Is.True");
		Assert.That(info.EstimatedSize, (IResolveConstraint)Is.EqualTo((long)info.PageCount * (long)info.PageSize), default(NUnitString), "info.EstimatedSize", "Is.EqualTo((long)info.PageCount * info.PageSize)");
	}

	[Test]
	public void GetBackupInfo_NonExistentFile_Throws()
	{
		string fakePath = Path.Combine(Path.GetTempPath(), "nonexistent.db");
		Assert.Throws<FileNotFoundException>(() =>
		{
			BackupExtensions.GetBackupInfo(fakePath);
		});
	}

	[Test]
	public async Task BackupAsync_CreatesValidCopy()
	{
		await using SQLiteAsyncConnection conn = new SQLiteAsyncConnection(_dbPath);
		await conn.CreateTableAsync<SimpleEntity>();
		await conn.InsertAsync(new SimpleEntity
		{
			Name = "AsyncTest",
			Age = 1,
			Score = 1.0,
			IsActive = true
		});
		await conn.InsertAsync(new SimpleEntity
		{
			Name = "AsyncTest2",
			Age = 2,
			Score = 2.0,
			IsActive = true
		});
		await conn.BackupAsync(_backupPath);
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.Table<SimpleEntity>().Count(), (IResolveConstraint)Is.EqualTo(2), default(NUnitString), "count", "Is.EqualTo(2)");
	}

	[Test]
	public void Backup_WithDifferentDatabaseName()
	{
		_conn.Execute("ATTACH DATABASE ? AS secondary", _dbPath + ".secondary");
		_conn.Execute("CREATE TABLE secondary.TestTable (Id INTEGER PRIMARY KEY, Value TEXT)");
		_conn.Execute("INSERT INTO secondary.TestTable (Value) VALUES ('Test')");
		_conn.Backup(_backupPath, "secondary");
		using SQLiteConnection backupConn = new SQLiteConnection(_backupPath);
		Assert.That(backupConn.ExecuteScalar<int>("SELECT COUNT(*) FROM TestTable"), (IResolveConstraint)Is.EqualTo(1), default(NUnitString), "count", "Is.EqualTo(1)");
		_conn.Execute("DETACH DATABASE secondary");
	}
}

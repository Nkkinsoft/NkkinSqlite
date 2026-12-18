using System;
using System.IO;
using System.Security.Cryptography;
using NkkinSqlite;
using NUnit.Framework;
using static NkkinSqlite.EncryptionExtensions;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for Encryption functionality
/// </summary>
[TestFixture]
public class EncryptionTests
{
    private string _dbPath = null!;
    private string _encryptedDbPath = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_enc_test_{Guid.NewGuid():N}.db");
        _encryptedDbPath = Path.Combine(Path.GetTempPath(), $"nkkin_enc_test_{Guid.NewGuid():N}.db");
    }

    [TearDown]
    public void TearDown()
    {
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
        if (File.Exists(_encryptedDbPath))
            File.Delete(_encryptedDbPath);
    }

    [Test]
    public void SetEncryptionKey_WithPassword_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        // With default SQLitePCLRaw bundle, encryption is not available
        Assert.Throws<InvalidOperationException>(() =>
            conn.SetEncryptionKey("test-password"));
    }

    [Test]
    public void SetEncryptionKey_WithByteArray_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        var key = new byte[32];
        Random.Shared.NextBytes(key);

        Assert.Throws<InvalidOperationException>(() =>
            conn.SetEncryptionKey(key));
    }

    [Test]
    public void ReKey_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        Assert.Throws<NotSupportedException>(() =>
            conn.ReKey("new-password"));
    }

    [Test]
    public void IsEncrypted_ReturnsFalseForPlainDatabase()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();
        conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        var isEncrypted = conn.IsEncrypted();
        Assert.That(isEncrypted, Is.False);
    }

    [Test]
    public void GetCipherVersion_ReturnsNullForPlainDatabase()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        var version = conn.GetCipherVersion();
        Assert.That(version, Is.Null);
    }

    [Test]
    public void GetEncryptionInfo_ReturnsNotEncrypted()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        var info = conn.GetEncryptionInfo();

        Assert.That(info.IsEncrypted, Is.False);
        Assert.That(info.ToString(), Does.Contain("not encrypted"));
    }

    [Test]
    public void VerifyKey_ReturnsFalseForPlainDatabase()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();

        var result = conn.VerifyKey("any-key");
        Assert.That(result, Is.False);
    }

    [Test]
    public void EncryptionConfig_DefaultValues()
    {
        var config = new EncryptionConfig();

        Assert.That(config.Algorithm, Is.EqualTo(EncryptionAlgorithm.Aes256CbcHmacSha256));
        Assert.That(config.PageSize, Is.EqualTo(4096));
        Assert.That(config.KdfIterations, Is.EqualTo(2));
        Assert.That(config.HmacPageSize, Is.EqualTo(32));
        Assert.That(config.UseLegacyFormat, Is.False);
        Assert.That(config.UseHmac, Is.True);
    }

    [Test]
    public void EncryptionAlgorithm_HasExpectedValues()
    {
        Assert.That(Enum.GetNames<EncryptionAlgorithm>(), Does.Contain("Aes256Cbc"));
        Assert.That(Enum.GetNames<EncryptionAlgorithm>(), Does.Contain("Aes256CbcHmacSha256"));
        Assert.That(Enum.GetNames<EncryptionAlgorithm>(), Does.Contain("Aes256CbcHmacSha512"));
        Assert.That(Enum.GetNames<EncryptionAlgorithm>(), Does.Contain("ChaCha20Poly1305"));
        Assert.That(Enum.GetNames<EncryptionAlgorithm>(), Does.Contain("Custom"));
    }

    [Test]
    public void KeyDerivationParams_DefaultValues()
    {
        var kdf = new KeyDerivationParams();

        Assert.That(kdf.KdfAlgorithm, Is.EqualTo("PBKDF2-HMAC-SHA256"));
        Assert.That(kdf.Iterations, Is.EqualTo(256000));
        Assert.That(kdf.SaltSize, Is.EqualTo(32));
        Assert.That(kdf.HmacAlgorithm, Is.EqualTo("HMAC-SHA256"));
    }

    [Test]
    public async Task SetEncryptionKeyAsync_WithAsyncConnection()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await conn.SetEncryptionKeyAsync("test-password"));
    }

    [Test]
    public async Task ReKeyAsync_WithAsyncConnection()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await conn.ReKeyAsync("new-password"));
    }

    [Test]
    public void EncryptDatabase_CreatesEncryptedCopy_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();
        conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        var config = new EncryptionConfig { Key = "password" };

        Assert.Throws<InvalidOperationException>(() =>
            EncryptionExtensions.EncryptDatabase(_dbPath, _encryptedDbPath, config));
    }

    [Test]
    public void DecryptDatabase_CreatesPlainCopy_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();
        conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        Assert.Throws<InvalidOperationException>(() =>
            EncryptionExtensions.DecryptDatabase(_dbPath, _encryptedDbPath, "password"));
    }

    [Test]
    public void ExportDecrypted_NotSupportedWithDefaultBundle()
    {
        using var conn = new SQLiteConnection(_dbPath);
        conn.CreateTable<SimpleEntity>();
        conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        var outputPath = Path.Combine(Path.GetTempPath(), $"export_{Guid.NewGuid():N}.sql");
        var config = new EncryptionConfig { Key = "password" };

        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                conn.ExportDecrypted(outputPath, config));
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    private class SimpleEntity
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
        public double Score { get; set; }
        public bool IsActive { get; set; }
    }
}
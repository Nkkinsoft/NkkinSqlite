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
using System.Buffers;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NkkinSqlite;

/// <summary>
/// Provides encryption support for SQLite databases using SQLCipher-compatible encryption.
/// </summary>
public static class EncryptionExtensions
{
    /// <summary>
    /// Supported encryption algorithms.
    /// </summary>
    public enum EncryptionAlgorithm
    {
        /// <summary>
        /// AES-256-CBC (default, SQLCipher compatible).
        /// </summary>
        Aes256Cbc,

        /// <summary>
        /// AES-256-CBC with HMAC-SHA256 (SQLCipher 4 default).
        /// </summary>
        Aes256CbcHmacSha256,

        /// <summary>
        /// AES-256-CBC with HMAC-SHA512.
        /// </summary>
        Aes256CbcHmacSha512,

        /// <summary>
        /// ChaCha20-Poly1305 (if supported by SQLCipher build).
        /// </summary>
        ChaCha20Poly1305,

        /// <summary>
        /// Custom algorithm (requires custom SQLCipher build).
        /// </summary>
        Custom
    }

    /// <summary>
    /// Key derivation function parameters.
    /// </summary>
    public sealed class KeyDerivationParams
    {
        /// <summary>
        /// Gets or sets the key derivation function (default: PBKDF2-HMAC-SHA256).
        /// </summary>
        public string KdfAlgorithm { get; set; } = "PBKDF2-HMAC-SHA256";

        /// <summary>
        /// Gets or sets the number of iterations (default: 256000 for PBKDF2).
        /// </summary>
        public int Iterations { get; set; } = 256000;

        /// <summary>
        /// Gets or sets the salt size in bytes (default: 32).
        /// </summary>
        public int SaltSize { get; set; } = 32;

        /// <summary>
        /// Gets or sets the HMAC algorithm (default: HMAC-SHA256).
        /// </summary>
        public string HmacAlgorithm { get; set; } = "HMAC-SHA256";
    }

    /// <summary>
    /// Encryption configuration for opening/creating encrypted databases.
    /// </summary>
    public sealed class EncryptionConfig
    {
        /// <summary>
        /// Gets or sets the encryption key (password or raw key).
        /// </summary>
        public object? Key { get; set; }

        /// <summary>
        /// Gets or sets the encryption algorithm.
        /// </summary>
        public EncryptionAlgorithm Algorithm { get; set; } = EncryptionAlgorithm.Aes256CbcHmacSha256;

        /// <summary>
        /// Gets or sets key derivation parameters.
        /// </summary>
        public KeyDerivationParams KeyDerivation { get; set; } = new();

        /// <summary>
        /// Gets or sets the page size (default: 4096).
        /// </summary>
        public int PageSize { get; set; } = 4096;

        /// <summary>
        /// Gets or sets the key derivation HMAC iterations (default: 2).
        /// </summary>
        public int KdfIterations { get; set; } = 2;

        /// <summary>
        /// Gets or sets the HMAC page size (default: 32).
        /// </summary>
        public int HmacPageSize { get; set; } = 32;

        /// <summary>
        /// Gets or sets whether to use legacy encryption format (SQLCipher 3 compatible).
        /// </summary>
        public bool UseLegacyFormat { get; set; } = false;

        /// <summary>
        /// Gets or sets whether to use HMAC for integrity verification.
        /// </summary>
        public bool UseHmac { get; set; } = true;

        /// <summary>
        /// Gets or sets the custom cipher page size (if using custom page size).
        /// </summary>
        public int? CipherPageSize { get; set; }
    }

    /// <summary>
    /// Sets the encryption key for the database.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="key">The encryption key (string password or byte[] raw key).</param>
    /// <param name="config">Optional encryption configuration.</param>
    /// <exception cref="NotSupportedException">Thrown if SQLCipher is not available.</exception>
    public static void SetEncryptionKey(
        this SQLiteConnection connection,
        object key,
        EncryptionConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);

        if (config == null)
            config = new EncryptionConfig { Key = key };
        else
            config.Key = key;

        SetEncryptionKeyInternal(connection, config);
    }

    /// <summary>
    /// Sets the encryption key asynchronously.
    /// </summary>
    public static async ValueTask SetEncryptionKeyAsync(
        this SQLiteAsyncConnection connection,
        object key,
        EncryptionConfig? config = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);

        await connection.AsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            connection.Connection.SetEncryptionKey(key, config);
        }
        finally
        {
            connection.AsyncLock.Release();
        }
    }

    private static void SetEncryptionKeyInternal(SQLiteConnection connection, EncryptionConfig config)
    {
        if (string.IsNullOrEmpty(connection.GetCipherVersion()))
            throw new InvalidOperationException("Database encryption requires a SQLite build with SQLCipher support.");

        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(config.Key);

        ObjectDisposedException.ThrowIf(connection.IsDisposed, connection);

        // Apply PRAGMA settings before setting key
        if (config.PageSize != 4096)
        {
            connection.Execute($"PRAGMA page_size = {config.PageSize}");
        }

        if (config.KdfIterations > 0)
        {
            connection.Execute($"PRAGMA kdf_iter = {config.KdfIterations}");
        }

        if (config.HmacPageSize > 0)
        {
            connection.Execute($"PRAGMA hmac_page_size = {config.HmacPageSize}");
        }

        if (config.UseLegacyFormat)
        {
            connection.Execute("PRAGMA cipher_compatibility = 3");
        }

        if (!config.UseHmac)
        {
            connection.Execute("PRAGMA cipher_use_hmac = OFF");
        }

        if (config.CipherPageSize.HasValue)
        {
            connection.Execute($"PRAGMA cipher_page_size = {config.CipherPageSize.Value}");
        }

        // Set the key
        var key = config.Key;
        string keyHex;

        if (key is string password)
        {
            // Use password directly (SQLCipher will derive key)
            connection.Execute($"PRAGMA key = '{EscapeSqlString(password)}'");
        }
        else if (key is byte[] keyBytes)
        {
            // Convert to hex string
            keyHex = Convert.ToHexString(keyBytes);
            connection.Execute($"PRAGMA key = \"x'{keyHex}'\"");
        }
        else
        {
            throw new ArgumentException("Key must be a string (password) or byte[] (raw key)", nameof(key));
        }

        // Verify key works by trying a simple query
        try
        {
            connection.ExecuteScalar<int>("SELECT 1");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Error || ex.Result == Result.NotADB)
        {
            throw new InvalidOperationException("Invalid encryption key or corrupted database", ex);
        }
    }

    /// <summary>
    /// Changes the encryption key for an already encrypted database.
    /// </summary>
    public static void ReKey(this SQLiteConnection connection, object newKey, EncryptionConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(newKey);

        if (config == null)
            config = new EncryptionConfig { Key = newKey };
        else
            config.Key = newKey;

        ReKeyInternal(connection, config);
    }

    private static void ReKeyInternal(SQLiteConnection connection, EncryptionConfig config)
    {
        SetEncryptionKeyInternal(connection, config);
        connection.Execute($"PRAGMA rekey = '{EscapeSqlString(config.Key?.ToString() ?? "")}'");
    }

    /// <summary>
    /// Changes the encryption key asynchronously.
    /// </summary>
    public static async ValueTask ReKeyAsync(
        this SQLiteAsyncConnection connection,
        object newKey,
        EncryptionConfig? config = null,
        CancellationToken cancellationToken = default)
    {
        await connection.AsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            connection.Connection.ReKey(newKey, config);
        }
        finally
        {
            connection.AsyncLock.Release();
        }
    }

    /// <summary>
    /// Checks if a database is encrypted.
    /// </summary>
    public static bool IsEncrypted(this SQLiteConnection connection, string databaseName = "main")
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            var result = connection.ExecuteScalar<string>($"PRAGMA {databaseName}.cipher_version");
            return !string.IsNullOrEmpty(result) && result != "0";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Gets the cipher version of an encrypted database.
    /// </summary>
    public static string? GetCipherVersion(this SQLiteConnection connection, string databaseName = "main")
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            return connection.ExecuteScalar<string>($"PRAGMA {databaseName}.cipher_version");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Verifies the encryption key without fully opening the database.
    /// </summary>
    public static bool VerifyKey(this SQLiteConnection connection, object key, EncryptionConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);

        try
        {
            var testConfig = config ?? new EncryptionConfig { Key = key };
            if (config != null)
                testConfig.Key = key;

            using var testConn = new SQLiteConnection(connection.DatabasePath, true);
            SetEncryptionKeyInternal(testConn, testConfig);
            testConn.Execute("SELECT 1");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Exports an encrypted database to a plaintext SQL dump.
    /// </summary>
    public static void ExportDecrypted(
        this SQLiteConnection connection,
        string outputPath,
        EncryptionConfig config)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(outputPath);
        ArgumentNullException.ThrowIfNull(config);

        // Open encrypted database
        SetEncryptionKeyInternal(connection, config);

        // Export to SQL
        ImportExportExtensions.ExportToSql(connection, outputPath, true);
    }

    /// <summary>
    /// Encrypts an existing plaintext database.
    /// </summary>
    public static void EncryptDatabase(
        string sourcePath,
        string destinationPath,
        EncryptionConfig config)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(config.Key);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Source database not found: {sourcePath}", sourcePath);

        // Copy source to destination
        File.Copy(sourcePath, destinationPath, true);

        // Open destination and encrypt
        using var conn = new SQLiteConnection(destinationPath);
        conn.SetEncryptionKey(config.Key, config);
    }

    /// <summary>
    /// Decrypts an encrypted database to a plaintext file.
    /// </summary>
    public static void DecryptDatabase(
        string sourcePath,
        string destinationPath,
        object key,
        EncryptionConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(key);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Source database not found: {sourcePath}", sourcePath);

        // Copy source to destination
        File.Copy(sourcePath, destinationPath, true);

        // Open destination and decrypt
        using var conn = new SQLiteConnection(destinationPath);
        conn.SetEncryptionKey(key, config);

        // Rekey to empty (decrypt)
        conn.Execute("PRAGMA rekey = ''");
    }

    /// <summary>
    /// Gets encryption status and information.
    /// </summary>
    public static EncryptionInfo GetEncryptionInfo(this SQLiteConnection connection, string databaseName = "main")
    {
        ArgumentNullException.ThrowIfNull(connection);

        var info = new EncryptionInfo
        {
            DatabaseName = databaseName,
            IsEncrypted = connection.IsEncrypted(databaseName),
        };

        if (!info.IsEncrypted) return info;

        return new EncryptionInfo
        {
            DatabaseName = databaseName,
            IsEncrypted = true,
            CipherVersion = connection.GetCipherVersion(databaseName),
            PageSize = connection.ExecuteScalar<int>($"PRAGMA {databaseName}.page_size"),
            CipherPageSize = connection.ExecuteScalar<int>($"PRAGMA {databaseName}.cipher_page_size"),
            KdfIterations = connection.ExecuteScalar<int>($"PRAGMA {databaseName}.kdf_iter"),
            HmacPageSize = connection.ExecuteScalar<int>($"PRAGMA {databaseName}.hmac_page_size"),
            UseHmac = connection.ExecuteScalar<int>($"PRAGMA {databaseName}.cipher_use_hmac") == 1,
        };
    }

    private static string EscapeSqlString(string input)
    {
        return input.Replace("'", "''");
    }
}

/// <summary>
/// Information about database encryption.
/// </summary>
public sealed class EncryptionInfo
{
    /// <summary>
    /// Gets the database name.
    /// </summary>
    public string DatabaseName { get; init; } = "main";

    /// <summary>
    /// Gets whether the database is encrypted.
    /// </summary>
    public bool IsEncrypted { get; init; }

    /// <summary>
    /// Gets the cipher version (e.g., "4" for SQLCipher 4).
    /// </summary>
    public string? CipherVersion { get; init; }

    /// <summary>
    /// Gets the database page size.
    /// </summary>
    public int PageSize { get; init; }

    /// <summary>
    /// Gets the cipher page size.
    /// </summary>
    public int CipherPageSize { get; init; }

    /// <summary>
    /// Gets the KDF iterations.
    /// </summary>
    public int KdfIterations { get; init; }

    /// <summary>
    /// Gets the HMAC page size.
    /// </summary>
    public int HmacPageSize { get; init; }

    /// <summary>
    /// Gets whether HMAC is enabled.
    /// </summary>
    public bool UseHmac { get; init; }

    /// <summary>
    /// Gets a summary string.
    /// </summary>
    public override string ToString()
    {
        if (!IsEncrypted)
            return "Database is not encrypted";

        return $"Encrypted (Cipher: {CipherVersion}, PageSize: {PageSize}, KDF Iterations: {KdfIterations}, HMAC: {UseHmac})";
    }
}
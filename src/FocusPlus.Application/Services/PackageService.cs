using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FocusPlus.Data.Consolidation;
using FocusPlus.Domain.Consolidation;

namespace FocusPlus.Application.Services;

/// <summary>Metadata of one encrypted <c>.fpcpkg</c> container, safe to show before an import.</summary>
public sealed record PackageInfo(
    string PackageId,
    string PackageSha256,
    DateTime CreatedAtUtc,
    int FormatVersion,
    int AppVersion,
    string SourceSiteCode,
    string SourceSiteName,
    ConsolidationCounts Counts);

/// <summary>
/// Reads and writes the encrypted <c>.fpcpkg</c> container: an AES-256-GCM envelope around the
/// UTF-8 JSON of a <see cref="ConsolidationEnvelope"/>.
/// </summary>
/// <remarks>
/// Layout (all integers little-endian): magic <c>FPCPKG1</c> (7 bytes), format version (uint16),
/// reserved (uint16, zero), PBKDF2 iterations (uint32), salt (16 bytes), nonce (12 bytes),
/// ciphertext length (uint32), ciphertext, GCM tag (16 bytes). The first 47 header bytes are the
/// GCM additional authenticated data. Every export uses a fresh salt and nonce, so identical data
/// yields the same <c>PackageId</c> but different file bytes and <c>PackageSha256</c>.
/// </remarks>
public sealed class PackageService(ConsolidationStore store)
{
    public const int CurrentFormatVersion = 1;
    public const int Pbkdf2Iterations = 210_000;
    public const int MinPassphraseLength = 8;
    public const int MaxPassphraseLength = 256;

    private const int MagicSize = 7;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int KeySize = 32;
    private const int TagSize = 16;
    private const int HeaderSize = 47;
    private const int MinFileSize = HeaderSize + TagSize;
    private const uint MaxIterations = 1_000_000;

    private static readonly byte[] Magic = "FPCPKG1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>
    /// Serialises <paramref name="envelope"/>, encrypts it and writes it atomically to
    /// <paramref name="path"/> (temporary sibling then rename). Never leaves a partial file and
    /// never includes the passphrase in the returned error detail.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "The public service API is instance-based; a later host wires it beside the store.")]
    public OperationResult<PackageInfo> Export(ConsolidationEnvelope envelope, string passphrase, string path)
    {
        if (envelope is null)
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.ValidationFailed, "envelope.required");
        }

        if (!TryNormalizePassphrase(passphrase, out var normalizedPassphrase, out var passphraseError))
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.ValidationFailed, passphraseError);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.ValidationFailed, "path.required");
        }

        if (!IsValidEnvelope(envelope))
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid, "package.envelope");
        }

        byte[] plaintext;
        try
        {
            plaintext = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid, ex.Message);
        }

        byte[] file;
        byte[] packageId;
        try
        {
            packageId = SHA256.HashData(plaintext);
            file = BuildContainer(plaintext, normalizedPassphrase);
        }
        catch (CryptographicException ex)
        {
            return OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid, ex.Message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var info = BuildInfo(envelope, packageId, file);
        var writeError = WriteAtomically(path, file);
        return writeError is null
            ? OperationResult<PackageInfo>.Ok(info)
            : OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid, writeError);
    }

    /// <summary>Decrypts and validates the container without touching the merge store.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "The public service API is instance-based; a later host wires it beside the store.")]
    public OperationResult<PackageInfo> Inspect(string path, string passphrase)
    {
        var decoded = Decode(path, passphrase);
        return decoded.Success && decoded.Value is { } payload
            ? OperationResult<PackageInfo>.Ok(payload.Info)
            : OperationResult<PackageInfo>.Fail(
                decoded.ErrorCode ?? ErrorCodes.PackageInvalid,
                decoded.Detail);
    }

    /// <summary>
    /// Decrypts the container and merges it through <see cref="ConsolidationStore.Apply"/>. The call
    /// always applies; when the package id is already present the store is idempotent and the result
    /// carries <see cref="ConsolidationApplyResult.AlreadyImported"/> instead of failing. A caller
    /// that needs a blocking duplicate error must call <see cref="Inspect"/> and
    /// <see cref="ConsolidationStore.IsImported"/> first.
    /// </summary>
    public OperationResult<ConsolidationApplyResult> Import(
        string path,
        string passphrase,
        string actor,
        bool commit)
    {
        var decoded = Decode(path, passphrase);
        if (!decoded.Success || decoded.Value is not { } payload)
        {
            return OperationResult<ConsolidationApplyResult>.Fail(
                decoded.ErrorCode ?? ErrorCodes.PackageInvalid,
                decoded.Detail);
        }

        if (string.IsNullOrWhiteSpace(actor))
        {
            return OperationResult<ConsolidationApplyResult>.Fail(
                ErrorCodes.ValidationFailed,
                "actor.required");
        }

        try
        {
            var result = store.Apply(
                payload.Envelope,
                payload.Info.PackageId,
                payload.Info.PackageSha256,
                actor,
                commit);
            return OperationResult<ConsolidationApplyResult>.Ok(result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException)
        {
            // The store rejects a structurally invalid envelope and any database failure
            // (its transaction has already rolled back); both surface as a package failure.
            return OperationResult<ConsolidationApplyResult>.Fail(ErrorCodes.PackageInvalid, "package.apply.failed");
        }
    }

    // ---- Container ------------------------------------------------------------------------

    private static byte[] BuildContainer(byte[] plaintext, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        var header = new byte[HeaderSize];
        var key = DeriveKey(passphrase, salt, Pbkdf2Iterations);

        try
        {
            Magic.CopyTo(header, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(7), CurrentFormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(9), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(11), Pbkdf2Iterations);
            salt.CopyTo(header, 15);
            nonce.CopyTo(header, 31);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(43), (uint)plaintext.Length);

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, header);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var file = new byte[HeaderSize + ciphertext.Length + TagSize];
        header.CopyTo(file, 0);
        ciphertext.CopyTo(file, HeaderSize);
        tag.CopyTo(file, HeaderSize + ciphertext.Length);
        return file;
    }

    private static string? WriteAtomically(string path, byte[] bytes)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ex.Message;
        }

        var tempPath = fullPath + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(tempPath, bytes);
            ApplyOwnerOnlyPermissions(tempPath);
            File.Move(tempPath, fullPath, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            TryDelete(tempPath);
            return ex.Message;
        }
    }

    private static void ApplyOwnerOnlyPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (PlatformNotSupportedException)
        {
            // Filesystem without Unix modes (some network shares); the atomic write still holds.
        }
        catch (IOException)
        {
            // Mode change is best effort; never fail an otherwise valid export over it.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort: the caller still gets the original failure.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    // ---- Decoding -------------------------------------------------------------------------

    private static OperationResult<PackagePayload> Decode(string path, string passphrase)
    {
        if (!TryNormalizePassphrase(passphrase, out var normalizedPassphrase, out var passphraseError))
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.ValidationFailed, passphraseError);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.path");
        }

        byte[] file;
        try
        {
            if (!File.Exists(path))
            {
                return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.missing");
            }

            file = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, ex.Message);
        }

        if (file.Length < MinFileSize)
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.truncated");
        }

        if (!file.AsSpan(0, MagicSize).SequenceEqual(Magic))
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.magic");
        }

        var header = file.AsSpan(0, HeaderSize);
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[7..]);
        if (version != CurrentFormatVersion)
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.version");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(header[9..]) != 0)
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.reserved");
        }

        var iterations = BinaryPrimitives.ReadUInt32LittleEndian(header[11..]);
        if (iterations is 0 or > MaxIterations)
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.iterations");
        }

        var ciphertextLength = BinaryPrimitives.ReadUInt32LittleEndian(header[43..]);
        if (ciphertextLength != (uint)(file.Length - MinFileSize))
        {
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.length");
        }

        var salt = header.Slice(15, SaltSize);
        var nonce = header.Slice(31, NonceSize);
        var ciphertext = file.AsSpan(HeaderSize, (int)ciphertextLength);
        var tag = file.AsSpan(HeaderSize + (int)ciphertextLength, TagSize);
        var plaintext = new byte[ciphertextLength];
        var key = DeriveKey(normalizedPassphrase, salt, (int)iterations);

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, header);
        }
        catch (CryptographicException)
        {
            // Wrong key or tampered bytes are indistinguishable; the UI message covers both.
            CryptographicOperations.ZeroMemory(plaintext);
            return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageWrongPassphrase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        try
        {
            ConsolidationEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<ConsolidationEnvelope>(plaintext, JsonOptions);
            }
            catch (JsonException ex)
            {
                return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, ex.Message);
            }

            if (envelope is null || !IsValidEnvelope(envelope))
            {
                return OperationResult<PackagePayload>.Fail(ErrorCodes.PackageInvalid, "package.envelope");
            }

            var packageId = SHA256.HashData(plaintext);
            var info = BuildInfo(envelope, packageId, file);
            return OperationResult<PackagePayload>.Ok(new PackagePayload(envelope, info));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    // ---- Helpers --------------------------------------------------------------------------

    private static bool TryNormalizePassphrase(
        string? passphrase,
        out string normalizedPassphrase,
        out string? error)
    {
        normalizedPassphrase = passphrase?.Trim() ?? string.Empty;
        if (normalizedPassphrase.Length is < MinPassphraseLength or > MaxPassphraseLength)
        {
            error = "passphrase.length";
            return false;
        }

        error = null;
        return true;
    }

    private static byte[] DeriveKey(string passphrase, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, KeySize);

    private static PackageInfo BuildInfo(
        ConsolidationEnvelope envelope,
        byte[] packageIdHash,
        byte[] file)
    {
        var sourceSite = envelope.SourceSite;
        var sourceName = !string.IsNullOrWhiteSpace(sourceSite.NameFr) ? sourceSite.NameFr : sourceSite.NameAr;
        return new PackageInfo(
            Convert.ToHexStringLower(packageIdHash),
            Convert.ToHexStringLower(SHA256.HashData(file)),
            envelope.CreatedAtUtc,
            envelope.FormatVersion,
            MajorVersion(envelope.AppVersion),
            sourceSite.Code,
            sourceName,
            envelope.Counts);
    }

    /// <summary>Major component of the free-form envelope app version ("1.1.0" becomes 1).</summary>
    private static int MajorVersion(string? appVersion)
    {
        if (string.IsNullOrWhiteSpace(appVersion))
        {
            return 0;
        }

        var token = appVersion.Trim().Split('.', '-', '+')[0];
        return int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major)
            ? major
            : 0;
    }

    private static bool IsValidEnvelope(ConsolidationEnvelope envelope) =>
        envelope.FormatVersion == CurrentFormatVersion
        && envelope.SourceSite is not null
        && !string.IsNullOrWhiteSpace(envelope.SourceSite.Code)
        && envelope.Sites is not null
        && envelope.Departments is not null
        && envelope.WorkRules is not null
        && envelope.Employees is not null
        && envelope.Devices is not null
        && envelope.Punches is not null
        && envelope.PunchLinks is not null
        && envelope.Adjustments is not null;

    private sealed record PackagePayload(ConsolidationEnvelope Envelope, PackageInfo Info);
}

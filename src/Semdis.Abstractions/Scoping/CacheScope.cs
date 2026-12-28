using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Scoping;

/// <summary>
/// Identifies the isolated partition that a cache entry belongs to.
/// </summary>
/// <remarks>
/// <para>
/// Every read and write names a scope explicitly. Two scopes are equal only when every field is
/// equal: strings are compared ordinally (case-sensitive, culture-insensitive) and the embedding
/// dimensions must match. Lookups never cross partitions, so an identical question or vector in a
/// different scope is always a miss.
/// </para>
/// <para>
/// All members are required and validated when set (text must not be blank or contain unpaired surrogates). Instances are immutable, and fields are
/// compared individually, so values containing separators cannot collide with one another.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var scope = new CacheScope
/// {
///     TenantId = "contoso",
///     AuthorizationScope = "role:support-agent",
///     KnowledgeRevision = "kb-2026-12-01",
///     RequestContext = "faq-assistant:v3",
///     EmbeddingModel = "text-embedding-3-small",
///     EmbeddingDimensions = 1536,
/// };
/// </code>
/// </example>
public sealed class CacheScope : IEquatable<CacheScope>
{
    private int _hashCode;
    private string? _fingerprint;

    /// <summary>Gets the tenant that owns the cached data.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space.</exception>
    public required string TenantId
    {
        get;
        init => field = RequireText(value);
    }

    /// <summary>
    /// Gets the authorization boundary, such as a role, permission set or group fingerprint, under
    /// which the cached answer was produced.
    /// </summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space.</exception>
    public required string AuthorizationScope
    {
        get;
        init => field = RequireText(value);
    }

    /// <summary>
    /// Gets the revision of the knowledge or source data that the cached answer was grounded in.
    /// Changing the revision moves lookups to a new, empty partition.
    /// </summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space.</exception>
    public required string KnowledgeRevision
    {
        get;
        init => field = RequireText(value);
    }

    /// <summary>
    /// Gets an identifier for the remaining request context that affects the answer, such as the
    /// application, instructions, model or options in effect.
    /// </summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space.</exception>
    public required string RequestContext
    {
        get;
        init => field = RequireText(value);
    }

    /// <summary>
    /// Gets the identifier of the embedding model that produced the vectors stored in this scope.
    /// Vectors from different models are never compared.
    /// </summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space.</exception>
    public required string EmbeddingModel
    {
        get;
        init => field = RequireText(value);
    }

    /// <summary>Gets the number of dimensions every embedding in this scope must have.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public required int EmbeddingDimensions
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, nameof(EmbeddingDimensions));
            field = value;
        }
    }

    /// <summary>
    /// Gets a stable identifier for this scope: <c>"v1:"</c> followed by 64 lowercase hexadecimal
    /// characters of a SHA-256 hash over every field. Equal scopes have equal fingerprints in every
    /// process and on every machine; changing any field changes it.
    /// </summary>
    /// <remarks>
    /// The fingerprint identifies a scope; it is not a secret and must not be used for authorization.
    /// In-process lookups do not use it.
    /// </remarks>
    public string Fingerprint
    {
        get
        {
            string? fingerprint = Volatile.Read(ref _fingerprint);
            if (fingerprint is null)
            {
                fingerprint = ComputeFingerprint();
                Volatile.Write(ref _fingerprint, fingerprint);
            }

            return fingerprint;
        }
    }

    /// <summary>
    /// Gets a stable identifier for a tenant, for a store that has to find the entries of one tenant: <c>"t1:"</c> followed by 64 lowercase
    /// hexadecimal characters of a SHA-256 hash of the id. It never equals the <see cref="Fingerprint"/> of a scope.
    /// </summary>
    /// <remarks>It is not a secret: anyone who can read it can test guesses of the tenant id, more easily than with the fingerprint of a scope.</remarks>
    /// <param name="tenantId">The tenant, as in <see cref="TenantId"/>.</param>
    /// <returns>The identifier.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is not a valid <see cref="TenantId"/>.</exception>
    public static string FingerprintOfTenant(string tenantId) =>
        AbstractionsConstants.Fingerprint.TenantPrefix
        + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AbstractionsConstants.Fingerprint.TenantDomain + RequireText(tenantId, nameof(tenantId)))));

    /// <inheritdoc />
    public bool Equals(CacheScope? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null
            && EmbeddingDimensions == other.EmbeddingDimensions
            && string.Equals(TenantId, other.TenantId, StringComparison.Ordinal)
            && string.Equals(AuthorizationScope, other.AuthorizationScope, StringComparison.Ordinal)
            && string.Equals(KnowledgeRevision, other.KnowledgeRevision, StringComparison.Ordinal)
            && string.Equals(RequestContext, other.RequestContext, StringComparison.Ordinal)
            && string.Equals(EmbeddingModel, other.EmbeddingModel, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as CacheScope);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        // The scope is immutable once constructed, so the hash is computed once and reused.
        int hashCode = _hashCode;
        if (hashCode == 0)
        {
            hashCode = HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(TenantId),
                StringComparer.Ordinal.GetHashCode(AuthorizationScope),
                StringComparer.Ordinal.GetHashCode(KnowledgeRevision),
                StringComparer.Ordinal.GetHashCode(RequestContext),
                StringComparer.Ordinal.GetHashCode(EmbeddingModel),
                EmbeddingDimensions);
            _hashCode = hashCode;
        }

        return hashCode;
    }

    /// <summary>Determines whether two scopes identify the same partition.</summary>
    /// <param name="left">The first scope to compare.</param>
    /// <param name="right">The second scope to compare.</param>
    /// <returns><see langword="true"/> if the scopes are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(CacheScope? left, CacheScope? right) =>
        left is null ? right is null : left.Equals(right);

    /// <summary>Determines whether two scopes identify different partitions.</summary>
    /// <param name="left">The first scope to compare.</param>
    /// <param name="right">The second scope to compare.</param>
    /// <returns><see langword="true"/> if the scopes differ; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(CacheScope? left, CacheScope? right) => !(left == right);

    private string ComputeFingerprint()
    {
        // Domain prefix, then each text field as a little-endian int32 UTF-8 byte count followed by
        // its bytes, then the dimensions. Length prefixes keep ("ab","c") apart from ("a","bc").
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(AbstractionsConstants.Fingerprint.Domain));
        Span<byte> number = stackalloc byte[AbstractionsConstants.Fingerprint.Int32ByteCount];
        foreach (string field in (ReadOnlySpan<string>)[TenantId, AuthorizationScope, KnowledgeRevision, RequestContext, EmbeddingModel])
        {
            byte[] bytes = Encoding.UTF8.GetBytes(field);
            BinaryPrimitives.WriteInt32LittleEndian(number, bytes.Length);
            hash.AppendData(number);
            hash.AppendData(bytes);
        }

        BinaryPrimitives.WriteInt32LittleEndian(number, EmbeddingDimensions);
        hash.AppendData(number);
        return AbstractionsConstants.Fingerprint.Prefix + Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Checks one text field of a scope.</summary>
    /// <param name="value">The value.</param>
    /// <param name="paramName">The name in the exception.</param>
    /// <returns><paramref name="value"/>.</returns>
    /// <exception cref="ArgumentException">The value is <see langword="null"/>, empty or white space, or has an unpaired surrogate.</exception>
    internal static string RequireText(string value, [CallerMemberName] string? paramName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (!IsWellFormedUtf16(value))
        {
            throw new ArgumentException(AbstractionsConstants.Messages.UnpairedSurrogate, paramName);
        }

        return value;
    }

    internal static bool IsWellFormedUtf16(string value)
    {
        int i = 0;
        while (i < value.Length)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return false;
                }

                i += 2;
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                return false;
            }

            i++;
        }

        return true;
    }
}

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Photos;

internal sealed class VerificationOptions
{
    public const int KeyMinLength = 32;

    /// <summary>A random secret that encrypts evidence. It is kept outside the database.</summary>
    public string EvidenceKey { get; set; } = "";
}

/// <summary>Encrypts what members send to be verified or about a claim, so that the database alone doesn't reveal it.</summary>
internal sealed class EvidenceVault(IOptions<VerificationOptions> options)
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key = HKDF.DeriveKey(
        HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(options.Value.EvidenceKey), KeySize,
        info: "coop-market evidence v1"u8.ToArray());

    /// <param name="content">What to hide.</param>
    /// <param name="ownerId">What it belongs to. It opens only with the same ID, so a copy elsewhere is useless.</param>
    public byte[] Lock(ReadOnlySpan<byte> content, Guid ownerId)
    {
        var locked = new byte[NonceSize + TagSize + content.Length];
        Span<byte> nonce = locked.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(
            nonce, content, locked.AsSpan(NonceSize + TagSize), locked.AsSpan(NonceSize, TagSize), ownerId.ToByteArray());
        return locked;
    }

    /// <returns>The content, or null when the key has changed or the content was tampered with.</returns>
    public byte[]? Open(ReadOnlySpan<byte> locked, Guid ownerId)
    {
        if (locked.Length < NonceSize + TagSize)
            return null;

        var content = new byte[locked.Length - NonceSize - TagSize];
        using var aes = new AesGcm(_key, TagSize);
        try
        {
            aes.Decrypt(
                locked[..NonceSize], locked[(NonceSize + TagSize)..], locked.Slice(NonceSize, TagSize), content,
                ownerId.ToByteArray());
            return content;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }
}

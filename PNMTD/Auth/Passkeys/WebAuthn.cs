using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace PNMTD.Auth.Passkeys;

/// <summary>Base64url without padding (RFC 4648 §5), as WebAuthn's JSON forms use it.</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Null for anything that isn't base64url (padding is tolerated).</summary>
    public static byte[]? Decode(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var s = text.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        if (s.Length % 4 == 1)
        {
            return null;
        }
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Why a ceremony failed: for the audit log only; the client hears a general refusal.</summary>
public sealed class WebAuthnException(string reason) : Exception(reason);

/// <summary>The COSE algorithms PNMT accepts (docs/more-features-2-plan.md §3.6): what YubiKeys, platform passkeys and Windows Hello use.</summary>
public static class CoseAlgorithms
{
    public const int Es256 = -7;
    public const int EdDsa = -8;
    public const int Rs256 = -257;

    public static readonly int[] Supported = [Es256, EdDsa, Rs256];
}

/// <summary>A credential's public key, read from its COSE_Key (RFC 9052 §7, RFC 9053 §2): verifies the authenticator's signatures.</summary>
public sealed class CoseKey
{
    private readonly int kty;
    private readonly byte[]? x;
    private readonly byte[]? y;
    private readonly byte[]? n;
    private readonly byte[]? e;

    public int Algorithm { get; }

    private CoseKey(int algorithm, int kty, byte[]? x, byte[]? y, byte[]? n, byte[]? e)
    {
        Algorithm = algorithm;
        this.kty = kty;
        this.x = x;
        this.y = y;
        this.n = n;
        this.e = e;
    }

    /// <summary>
    /// The key of <paramref name="cose"/>: EC2 on P-256 with ES256, OKP Ed25519 with EdDSA, or RSA (at least 2048 bits) with RS256.
    /// Anything else is refused.
    /// </summary>
    public static CoseKey Read(ReadOnlyMemory<byte> cose)
    {
        try
        {
            var reader = new CborReader(cose, CborConformanceMode.Lax);
            var key = Read(reader);
            if (reader.BytesRemaining != 0)
            {
                throw new WebAuthnException("trailing bytes after the COSE key");
            }
            return key;
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new WebAuthnException("the public key is not a COSE key: " + ex.Message);
        }
    }

    /// <summary>Reads one COSE_Key at the reader's position (inside the attested credential data, where more may follow).</summary>
    internal static CoseKey Read(CborReader reader)
    {
        // Labels by key type (RFC 9053 §7): -1 is the curve (EC2, OKP) or n (RSA), -2 is x (EC2, OKP) or e (RSA), -3 is y (EC2).
        int? kty = null, alg = null, crv = null;
        byte[]? minus1 = null, minus2 = null, minus3 = null;
        var count = reader.ReadStartMap() ?? throw new WebAuthnException("a COSE key of indefinite length");
        for (var i = 0; i < count; i++)
        {
            switch (reader.ReadInt32())
            {
                case 1:
                    kty = reader.ReadInt32();
                    break;
                case 3:
                    alg = reader.ReadInt32();
                    break;
                case -1 when reader.PeekState() == CborReaderState.ByteString:
                    minus1 = reader.ReadByteString();
                    break;
                case -1:
                    crv = reader.ReadInt32();
                    break;
                case -2:
                    minus2 = reader.ReadByteString();
                    break;
                case -3:
                    minus3 = reader.ReadByteString();
                    break;
                default:
                    reader.SkipValue();
                    break;
            }
        }
        reader.ReadEndMap();
        switch (kty, alg)
        {
            case (2, CoseAlgorithms.Es256):
                if (crv != 1 || minus2 is not { Length: 32 } || minus3 is not { Length: 32 })
                {
                    throw new WebAuthnException("an ES256 key that is not on P-256");
                }
                return new CoseKey(CoseAlgorithms.Es256, 2, minus2, minus3, null, null);
            case (1, CoseAlgorithms.EdDsa):
                if (crv != 6 || minus2 is not { Length: 32 })
                {
                    throw new WebAuthnException("an EdDSA key that is not Ed25519");
                }
                return new CoseKey(CoseAlgorithms.EdDsa, 1, minus2, null, null, null);
            case (3, CoseAlgorithms.Rs256):
                if (minus1 is null || minus1.SkipWhile(b => b == 0).Count() < 256 || minus2 is not { Length: > 0 and <= 8 })
                {
                    throw new WebAuthnException("an RS256 key shorter than 2048 bits");
                }
                return new CoseKey(CoseAlgorithms.Rs256, 3, null, null, minus1, minus2);
            default:
                throw new WebAuthnException($"an unsupported key (kty {kty?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}, alg {alg?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"})");
        }
    }

    /// <summary>The authenticator's signature over <paramref name="data"/>: DER-encoded ECDSA, Ed25519, or PKCS #1 v1.5 with SHA-256.</summary>
    public bool Verify(byte[] data, byte[] signature)
    {
        try
        {
            switch (kty)
            {
                case 2:
                    using (var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } }))
                    {
                        return ec.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
                    }
                case 1:
                    var verifier = new Ed25519Signer();
                    verifier.Init(false, new Ed25519PublicKeyParameters(x, 0));
                    verifier.BlockUpdate(data, 0, data.Length);
                    return verifier.VerifySignature(signature);
                case 3:
                    using (var rsa = RSA.Create(new RSAParameters { Modulus = n, Exponent = e }))
                    {
                        return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    }
                default:
                    return false;
            }
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>The authenticator data (WebAuthn §6.1): the RP ID hash, the flags, the counter, and on registration the credential.</summary>
public sealed record AuthenticatorData(byte[] RpIdHash, byte Flags, uint SignCount, Guid AaGuid, byte[]? CredentialId, byte[]? CredentialPublicKey)
{
    public bool UserPresent => (Flags & 0x01) != 0;

    public bool UserVerified => (Flags & 0x04) != 0;

    public bool BackupEligible => (Flags & 0x08) != 0;

    public bool BackedUp => (Flags & 0x10) != 0;

    public bool HasCredential => (Flags & 0x40) != 0;

    public static AuthenticatorData Parse(byte[] data)
    {
        if (data.Length < 37)
        {
            throw new WebAuthnException("the authenticator data is too short");
        }
        var flags = data[32];
        var count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(33, 4));
        if ((flags & 0x40) == 0)
        {
            return new AuthenticatorData(data[..32], flags, count, Guid.Empty, null, null);
        }
        if (data.Length < 55)
        {
            throw new WebAuthnException("the attested credential data is too short");
        }
        var aaguid = new Guid(data.AsSpan(37, 16), bigEndian: true);
        var idLength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(53, 2));
        if (idLength is 0 or > 1023 || data.Length < 55 + idLength + 1)
        {
            throw new WebAuthnException("a credential ID of the wrong length");
        }
        var credentialId = data[55..(55 + idLength)];
        var keyStart = 55 + idLength;
        // The key is one CBOR item; extensions (the ED flag) may follow it.
        var reader = new CborReader(data.AsMemory(keyStart), CborConformanceMode.Lax);
        try
        {
            CoseKey.Read(reader);
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new WebAuthnException("the credential's public key is not a COSE key: " + ex.Message);
        }
        var keyEnd = data.Length - reader.BytesRemaining;
        if (reader.BytesRemaining != 0 && (flags & 0x80) == 0)
        {
            throw new WebAuthnException("bytes after the public key without the extension flag");
        }
        return new AuthenticatorData(data[..32], flags, count, aaguid, credentialId, data[keyStart..keyEnd]);
    }
}

/// <summary>What the relying party expects of a ceremony: its RP ID, the origins the browser may report, the challenge sent.</summary>
public sealed record WebAuthnExpectation(string RpId, IReadOnlyCollection<string> Origins, byte[] Challenge, bool RequireUserVerification);

/// <summary>A credential just registered and verified.</summary>
public sealed record VerifiedRegistration(byte[] CredentialId, byte[] PublicKey, int Algorithm, uint SignCount, Guid AaGuid, bool UserVerified,
    bool BackupEligible, bool BackedUp);

/// <summary>A sign-in's assertion, verified against the stored key.</summary>
public sealed record VerifiedAssertion(uint SignCount, bool UserVerified, bool BackedUp);

/// <summary>
/// The two ceremonies of WebAuthn Level 2 (§7.1 registering, §7.2 signing in), for attestation "none"
/// (docs/more-features-2-plan.md §3.6): PNMT doesn't ask which model a key is, so the attestation statement isn't checked, only
/// what the browser and the authenticator signed for this RP and this challenge.
/// </summary>
public static class WebAuthnVerifier
{
    public static VerifiedRegistration VerifyRegistration(WebAuthnExpectation expected, byte[] clientDataJson, byte[] attestationObject,
        IReadOnlyCollection<int> allowedAlgorithms)
    {
        CheckClientData(clientDataJson, "webauthn.create", expected);
        byte[] authDataBytes;
        try
        {
            var reader = new CborReader(attestationObject, CborConformanceMode.Lax);
            authDataBytes = ReadAuthData(reader);
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new WebAuthnException("the attestation object is not CBOR: " + ex.Message);
        }
        var authData = AuthenticatorData.Parse(authDataBytes);
        CheckAuthData(authData, expected);
        if (!authData.HasCredential || authData.CredentialId is null || authData.CredentialPublicKey is null)
        {
            throw new WebAuthnException("no attested credential data");
        }
        var key = CoseKey.Read(authData.CredentialPublicKey);
        if (!allowedAlgorithms.Contains(key.Algorithm))
        {
            throw new WebAuthnException($"algorithm {key.Algorithm} was not offered");
        }
        return new VerifiedRegistration(authData.CredentialId, authData.CredentialPublicKey, key.Algorithm, authData.SignCount, authData.AaGuid,
            authData.UserVerified, authData.BackupEligible, authData.BackedUp);
    }

    /// <summary>
    /// The assertion against <paramref name="publicKey"/>. The caller has found the credential by its ID and checked that the user
    /// handle, when sent, is its user's; the counter's rule (§6.1.1) is checked here against <paramref name="storedSignCount"/>.
    /// </summary>
    public static VerifiedAssertion VerifyAssertion(WebAuthnExpectation expected, byte[] clientDataJson, byte[] authenticatorData, byte[] signature,
        byte[] publicKey, long storedSignCount)
    {
        CheckClientData(clientDataJson, "webauthn.get", expected);
        var authData = AuthenticatorData.Parse(authenticatorData);
        CheckAuthData(authData, expected);
        var key = CoseKey.Read(publicKey);
        var signed = new byte[authenticatorData.Length + 32];
        authenticatorData.CopyTo(signed, 0);
        SHA256.HashData(clientDataJson, signed.AsSpan(authenticatorData.Length));
        if (!key.Verify(signed, signature))
        {
            throw new WebAuthnException("the signature does not verify");
        }
        if ((authData.SignCount != 0 || storedSignCount != 0) && authData.SignCount <= storedSignCount)
        {
            throw new WebAuthnException($"the signature counter went from {storedSignCount} to {authData.SignCount}: a cloned authenticator?");
        }
        return new VerifiedAssertion(authData.SignCount, authData.UserVerified, authData.BackedUp);
    }

    private static byte[] ReadAuthData(CborReader reader)
    {
        byte[]? authData = null;
        var count = reader.ReadStartMap() ?? throw new WebAuthnException("an attestation object of indefinite length");
        for (var i = 0; i < count; i++)
        {
            var label = reader.ReadTextString();
            if (label == "authData")
            {
                authData = reader.ReadByteString();
            }
            else
            {
                // fmt and attStmt: attestation "none" doesn't check them (§3.6).
                reader.SkipValue();
            }
        }
        reader.ReadEndMap();
        return authData ?? throw new WebAuthnException("no authData in the attestation object");
    }

    private static void CheckClientData(byte[] clientDataJson, string type, WebAuthnExpectation expected)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(clientDataJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new WebAuthnException("the client data is not JSON");
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new WebAuthnException("the client data is not a JSON object");
        }
        if (Text(root, "type") != type)
        {
            throw new WebAuthnException($"the client data's type is not {type}");
        }
        var challenge = Base64Url.Decode(Text(root, "challenge"));
        if (challenge is null || !CryptographicOperations.FixedTimeEquals(challenge, expected.Challenge))
        {
            throw new WebAuthnException("not the challenge sent");
        }
        var origin = Text(root, "origin");
        if (origin is null || !expected.Origins.Contains(origin, StringComparer.Ordinal))
        {
            throw new WebAuthnException($"the origin {origin ?? "(none)"} is not PNMT's");
        }
        if (root.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind == JsonValueKind.True)
        {
            throw new WebAuthnException("a cross-origin request");
        }
    }

    private static void CheckAuthData(AuthenticatorData authData, WebAuthnExpectation expected)
    {
        if (!CryptographicOperations.FixedTimeEquals(authData.RpIdHash, SHA256.HashData(Encoding.UTF8.GetBytes(expected.RpId))))
        {
            throw new WebAuthnException("the credential is for another RP ID");
        }
        if (!authData.UserPresent)
        {
            throw new WebAuthnException("the user was not present");
        }
        if (expected.RequireUserVerification && !authData.UserVerified)
        {
            throw new WebAuthnException("the authenticator did not verify the user (PIN or biometrics)");
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Passkeys;

namespace PNMTD.Tests.Auth;

/// <summary>
/// An authenticator in software (docs/more-features-2-plan.md §3.9): it makes credentials and signs assertions as a browser would hand
/// them over, with ES256 (platform passkeys, YubiKeys), EdDSA (YubiKeys) or RS256 (Windows Hello). <see cref="VerifiesUser"/> false is a
/// security key without a PIN; <see cref="CountsSignatures"/> false a synced passkey, whose counter stays 0.
/// </summary>
public sealed class SoftwareAuthenticator
{
    public enum KeyType { Es256, EdDsa, Rs256 }

    private readonly KeyType type;
    private readonly ECDsa? ec;
    private readonly RSA? rsa;
    private readonly Ed25519PrivateKeyParameters? ed;

    public SoftwareAuthenticator(KeyType type = KeyType.Es256)
    {
        this.type = type;
        switch (type)
        {
            case KeyType.Es256:
                ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                break;
            case KeyType.Rs256:
                rsa = RSA.Create(2048);
                break;
            default:
                var generator = new Ed25519KeyPairGenerator();
                generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
                ed = (Ed25519PrivateKeyParameters)generator.GenerateKeyPair().Private;
                break;
        }
    }

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    public uint Counter { get; set; }

    public bool VerifiesUser { get; set; } = true;

    public bool CountsSignatures { get; set; } = true;

    public string Origin { get; set; } = "http://localhost";

    public string RpId { get; set; } = "localhost";

    public byte[]? UserHandle { get; private set; }

    public string Id => Base64Url.Encode(CredentialId);

    /// <summary>What <c>navigator.credentials.create()</c> answers.</summary>
    public PasskeyCredential Create(PasskeyCreationOptions options, bool? discoverable = true, string? challenge = null)
    {
        UserHandle = Base64Url.Decode(options.User.Id);
        var clientData = ClientData("webauthn.create", challenge ?? options.Challenge);
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(3);
        writer.WriteTextString("fmt");
        writer.WriteTextString("none");
        writer.WriteTextString("attStmt");
        writer.WriteStartMap(0);
        writer.WriteEndMap();
        writer.WriteTextString("authData");
        writer.WriteByteString(AuthData(attested: true));
        writer.WriteEndMap();
        return new PasskeyCredential
        {
            Id = Id,
            RawId = Id,
            Type = "public-key",
            Response = new PasskeyCredentialResponse
            {
                ClientDataJson = Base64Url.Encode(clientData),
                AttestationObject = Base64Url.Encode(writer.Encode()),
                Transports = ["usb", "nfc"],
            },
            ClientExtensionResults = new PasskeyClientExtensionResults { CredProps = new PasskeyCredProps { Rk = discoverable } },
        };
    }

    /// <summary>What <c>navigator.credentials.get()</c> answers; <paramref name="tamper"/> spoils the signature.</summary>
    public PasskeyCredential Get(PasskeyRequestOptions options, bool sendUserHandle = true, bool tamper = false, string? challenge = null)
    {
        if (CountsSignatures)
        {
            Counter++;
        }
        var clientData = ClientData("webauthn.get", challenge ?? options.Challenge);
        var authData = AuthData(attested: false);
        var signature = Sign([.. authData, .. SHA256.HashData(clientData)]);
        if (tamper)
        {
            signature[^1] ^= 0x55;
        }
        return new PasskeyCredential
        {
            Id = Id,
            RawId = Id,
            Type = "public-key",
            Response = new PasskeyCredentialResponse
            {
                ClientDataJson = Base64Url.Encode(clientData),
                AuthenticatorData = Base64Url.Encode(authData),
                Signature = Base64Url.Encode(signature),
                UserHandle = sendUserHandle && UserHandle is not null ? Base64Url.Encode(UserHandle) : null,
            },
        };
    }

    private byte[] ClientData(string kind, string challenge) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object> { ["type"] = kind, ["challenge"] = challenge, ["origin"] = Origin, ["crossOrigin"] = false }));

    public byte[] AuthData(bool attested)
    {
        var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)));
        data.Add((byte)(0x01 | (VerifiesUser ? 0x04 : 0) | (attested ? 0x40 : 0)));
        var counter = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counter, Counter);
        data.AddRange(counter);
        if (attested)
        {
            data.AddRange(new byte[16]);
            data.Add((byte)(CredentialId.Length >> 8));
            data.Add((byte)CredentialId.Length);
            data.AddRange(CredentialId);
            data.AddRange(CoseKey());
        }
        return [.. data];
    }

    public byte[] CoseKey()
    {
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        switch (type)
        {
            case KeyType.Es256:
                var p = ec!.ExportParameters(false);
                writer.WriteStartMap(5);
                writer.WriteInt32(1);
                writer.WriteInt32(2);
                writer.WriteInt32(3);
                writer.WriteInt32(-7);
                writer.WriteInt32(-1);
                writer.WriteInt32(1);
                writer.WriteInt32(-2);
                writer.WriteByteString(p.Q.X);
                writer.WriteInt32(-3);
                writer.WriteByteString(p.Q.Y);
                break;
            case KeyType.Rs256:
                var r = rsa!.ExportParameters(false);
                writer.WriteStartMap(4);
                writer.WriteInt32(1);
                writer.WriteInt32(3);
                writer.WriteInt32(3);
                writer.WriteInt32(-257);
                writer.WriteInt32(-1);
                writer.WriteByteString(r.Modulus);
                writer.WriteInt32(-2);
                writer.WriteByteString(r.Exponent);
                break;
            default:
                writer.WriteStartMap(4);
                writer.WriteInt32(1);
                writer.WriteInt32(1);
                writer.WriteInt32(3);
                writer.WriteInt32(-8);
                writer.WriteInt32(-1);
                writer.WriteInt32(6);
                writer.WriteInt32(-2);
                writer.WriteByteString(ed!.GeneratePublicKey().GetEncoded());
                break;
        }
        writer.WriteEndMap();
        return writer.Encode();
    }

    private byte[] Sign(byte[] data)
    {
        switch (type)
        {
            case KeyType.Es256:
                return ec!.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            case KeyType.Rs256:
                return rsa!.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            default:
                var signer = new Ed25519Signer();
                signer.Init(true, ed);
                signer.BlockUpdate(data, 0, data.Length);
                return signer.GenerateSignature();
        }
    }
}

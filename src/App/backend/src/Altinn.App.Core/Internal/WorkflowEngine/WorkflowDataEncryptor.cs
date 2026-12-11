using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>What an encrypted value is. Each kind has its own key, so a value of one kind never decrypts as another.</summary>
internal enum WorkflowDataKind
{
    CallbackState,
    CommandPayload,
    MailboxDelivery,
}

/// <summary>
/// Encrypts the callback state, command payloads and forwarded mailbox messages the app hands the workflow engine, so
/// the engine's database does not hold them in readable form. The engine parses none of them, so it needs no key.
/// </summary>
/// <remarks>
/// Only writing follows <see cref="AppSettings.EncryptWorkflowEngineData"/>. Reading recognizes an encrypted value by
/// its <see cref="Marker"/> and passes anything else through, so workflows written before the setting changed keep
/// running. The key is derived from the same app code that signs the state and the callback token, and an encrypted
/// value names the code it was written with, so rotation works the same way and an expired code decrypts nothing.
/// <para>
/// The nonce is an HMAC of the plaintext, so the same value encrypts the same way under the same code. The engine
/// hashes each step's command, payload included, into the fingerprint it checks an idempotency key against, and a
/// retried enqueue rebuilds the payload. A random nonce would make that retry a conflict. An equal nonce only ever
/// comes with an equal plaintext, so reusing it reveals no more than that two values are the same.
/// </para>
/// <para>
/// Encryption uses the signing code, which all pods switch to within the clock skew between them (see
/// <see cref="AppCodeRotation"/>), so a retry encrypts under the same code unless it falls within that skew of the
/// switch or crosses it. Such a retry, or one across a deploy that changes the setting, is refused as a conflict, as a
/// different transition at the same instance version is.
/// </para>
/// </remarks>
internal sealed class WorkflowDataEncryptor
{
    /// <summary>Starts every encrypted value. A plain state or payload is JSON, so it never starts with it.</summary>
    internal const string Marker = "enc.v1.";

    private const int NonceSize = 12;
    private const int TagSize = 16;

    // Same skew as WorkflowStateSigner, so an encrypted value fails together with the state and the callback token.
    private static readonly TimeSpan _clockSkew = TimeSpan.FromMinutes(5);

    private readonly IWorkflowCallbackSecretProvider _secretProvider;
    private readonly TimeProvider _timeProvider;

    public WorkflowDataEncryptor(
        IWorkflowCallbackSecretProvider secretProvider,
        IOptions<AppSettings> appSettings,
        IHostEnvironment hostEnvironment,
        TimeProvider? timeProvider = null
    )
    {
        _secretProvider = secretProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
        // Only development is left readable, so staging runs what production runs. An environment name the app does
        // not recognize encrypts, so a misnamed production environment is covered.
        EncryptsOnWrite =
            appSettings.Value.EncryptWorkflowEngineData
            ?? AltinnEnvironments.GetHostingEnvironment(hostEnvironment) is not HostingEnvironment.Development;
    }

    /// <summary>Whether <see cref="Protect"/> encrypts.</summary>
    public bool EncryptsOnWrite { get; }

    /// <summary>
    /// The value to hand the engine: encrypted when <see cref="EncryptsOnWrite"/>, otherwise as it is. A value that
    /// already starts with the <see cref="Marker"/> is always encrypted, so <see cref="Unprotect"/> never mistakes it
    /// for ciphertext.
    /// </summary>
    /// <param name="plaintext">The value to protect.</param>
    /// <param name="kind">What the value is.</param>
    /// <param name="binding">What the value belongs to, if anything; see <see cref="Encrypt"/>.</param>
    public string Protect(string plaintext, WorkflowDataKind kind, string? binding = null) =>
        EncryptsOnWrite || IsEncrypted(plaintext) ? Encrypt(plaintext, kind, binding) : plaintext;

    /// <summary>
    /// The plain value of something the engine handed back: decrypted when it carries the <see cref="Marker"/>,
    /// otherwise as it is. Throws <see cref="WorkflowCallbackStateException"/> when an encrypted value cannot be read.
    /// </summary>
    public string Unprotect(string value, WorkflowDataKind kind, string? binding = null) =>
        IsEncrypted(value) ? Decrypt(value, kind, binding) : value;

    public static bool IsEncrypted(string value) => value.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>
    /// The binding of a command payload: the instance and the command it was written for, so it decrypts only for
    /// that command on that instance. The instance id has a fixed length and the command key is length-prefixed, so
    /// no two pairs give the same binding.
    /// </summary>
    public static string CommandPayloadBinding(Guid instanceGuid, string commandKey) =>
        string.Create(CultureInfo.InvariantCulture, $"{instanceGuid:N}:{commandKey.Length}:{commandKey}");

    /// <summary>
    /// <c>enc.v1.{base64url(code id)}.{base64url(nonce ‖ ciphertext ‖ tag)}</c>, AES-256-GCM under a key derived from
    /// the signing code, with everything before the ciphertext as associated data.
    /// The nonce is the first bytes of an HMAC-SHA256 of the associated data's length, the associated data and the
    /// plaintext, under a key of its own.
    /// </summary>
    /// <param name="plaintext">The value to encrypt.</param>
    /// <param name="kind">What the value is.</param>
    /// <param name="binding">
    /// What the value belongs to, such as one mailbox delivery. It goes into the nonce and the associated data but not
    /// the value, so equal plaintexts with other bindings encrypt differently and the value decrypts only with the
    /// same binding.
    /// </param>
    public string Encrypt(string plaintext, WorkflowDataKind kind, string? binding = null)
    {
        AppCode code = _secretProvider.GetSigningSecret();
        string header = $"{Marker}{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(code.Id))}.";

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] sealedBytes = new byte[NonceSize + plainBytes.Length + TagSize];
        Span<byte> nonce = sealedBytes.AsSpan(0, NonceSize);
        Span<byte> ciphertext = sealedBytes.AsSpan(NonceSize, plainBytes.Length);
        Span<byte> tag = sealedBytes.AsSpan(NonceSize + plainBytes.Length, TagSize);
        byte[] headerBytes = AssociatedData(header, binding);

        using (
            var hmac = IncrementalHash.CreateHMAC(
                HashAlgorithmName.SHA256,
                DeriveKey(code.Code, kind, KeyPurpose.Nonce)
            )
        )
        {
            // The length marks where the associated data ends, so no other split of the same bytes into binding and
            // plaintext gives this nonce.
            Span<byte> associatedDataLength = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32BigEndian(associatedDataLength, headerBytes.Length);
            hmac.AppendData(associatedDataLength);
            hmac.AppendData(headerBytes);
            hmac.AppendData(plainBytes);
            Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
            hmac.GetHashAndReset(mac);
            mac[..NonceSize].CopyTo(nonce);
        }

        using var aes = new AesGcm(DeriveKey(code.Code, kind, KeyPurpose.Encryption), TagSize);
        aes.Encrypt(nonce, plainBytes, ciphertext, tag, headerBytes);

        return header + Base64Url.EncodeToString(sealedBytes);
    }

    /// <summary>
    /// Reverses <see cref="Encrypt"/>. Throws <see cref="WorkflowCallbackStateException"/> on any failure (malformed
    /// value, unknown or expired code, wrong kind, tampering) without saying which.
    /// </summary>
    public string Decrypt(string value, WorkflowDataKind kind, string? binding = null)
    {
        if (!IsEncrypted(value))
            throw new WorkflowCallbackStateException("Workflow data is not encrypted.");

        int separator = value.IndexOf('.', Marker.Length);
        if (separator < 0)
            throw new WorkflowCallbackStateException("Encrypted workflow data is malformed.");

        string header = value[..(separator + 1)];
        string codeId;
        byte[] sealedBytes;
        try
        {
            codeId = Encoding.UTF8.GetString(
                Base64Url.DecodeFromChars(value.AsSpan(Marker.Length, separator - Marker.Length))
            );
            sealedBytes = Base64Url.DecodeFromChars(value.AsSpan(separator + 1));
        }
        catch (FormatException ex)
        {
            throw new WorkflowCallbackStateException("Encrypted workflow data is malformed.", ex);
        }

        if (sealedBytes.Length < NonceSize + TagSize)
            throw new WorkflowCallbackStateException("Encrypted workflow data is malformed.");

        AppCode code = FindValidCode(codeId);

        int ciphertextLength = sealedBytes.Length - NonceSize - TagSize;
        byte[] plainBytes = new byte[ciphertextLength];
        try
        {
            using var aes = new AesGcm(DeriveKey(code.Code, kind, KeyPurpose.Encryption), TagSize);
            aes.Decrypt(
                sealedBytes.AsSpan(0, NonceSize),
                sealedBytes.AsSpan(NonceSize, ciphertextLength),
                sealedBytes.AsSpan(NonceSize + ciphertextLength, TagSize),
                plainBytes,
                AssociatedData(header, binding)
            );
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new WorkflowCallbackStateException("Encrypted workflow data could not be decrypted.", ex);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

    private static byte[] AssociatedData(string header, string? binding) =>
        Encoding.UTF8.GetBytes(binding is null ? header : header + binding);

    private AppCode FindValidCode(string codeId)
    {
        IReadOnlyList<AppCode> codes;
        try
        {
            codes = _secretProvider.GetValidationSecrets();
        }
        catch (WorkflowCallbackSecretNotFoundException ex)
        {
            throw new WorkflowCallbackStateException(
                "No workflow callback secret is available to decrypt workflow data.",
                ex
            );
        }

        AppCode code =
            codes.FirstOrDefault(c => c.Id == codeId)
            ?? throw new WorkflowCallbackStateException("Encrypted workflow data references an unknown secret.");

        if (_timeProvider.GetUtcNow() > code.ExpiresAt + _clockSkew)
            throw new WorkflowCallbackStateException("Encrypted workflow data was written with an expired secret.");

        return code;
    }

    /// <summary>
    /// HKDF-SHA256 over the app code, with the kind and purpose in the info. The signer keys HMAC with the code itself
    /// or an HMAC of it, so these keys are independent of every signing key.
    /// </summary>
    private static byte[] DeriveKey(string code, WorkflowDataKind kind, KeyPurpose purpose)
    {
        string kindInfo = kind switch
        {
            WorkflowDataKind.CallbackState => "callback-state",
            WorkflowDataKind.CommandPayload => "command-payload",
            WorkflowDataKind.MailboxDelivery => "mailbox-delivery",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        string info = purpose switch
        {
            KeyPurpose.Encryption => $"altinn:workflow-engine:encryption:v1:{kindInfo}",
            KeyPurpose.Nonce => $"altinn:workflow-engine:encryption-nonce:v1:{kindInfo}",
            _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, null),
        };
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(code),
            outputLength: 32,
            salt: [],
            info: Encoding.UTF8.GetBytes(info)
        );
    }

    private enum KeyPurpose
    {
        Encryption,
        Nonce,
    }
}

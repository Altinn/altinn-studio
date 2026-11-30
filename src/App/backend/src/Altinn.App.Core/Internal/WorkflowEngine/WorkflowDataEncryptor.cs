using System.Buffers.Text;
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
}

/// <summary>
/// Encrypts the callback state and command payloads the app hands the workflow engine, so the engine's database holds
/// no readable instance data. The engine never parses either, so it needs no key.
/// </summary>
/// <remarks>
/// Only writing follows <see cref="AppSettings.EncryptWorkflowEngineData"/>. Reading recognizes an encrypted value by
/// its <see cref="Marker"/> and passes anything else through, so workflows written before the setting changed keep
/// running. The key is derived from the same app code that signs the state and the callback token, and an encrypted
/// value names the code it was written with, so rotation works the same way and an expired code decrypts nothing.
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
        EncryptsOnWrite =
            appSettings.Value.EncryptWorkflowEngineData
            ?? AltinnEnvironments.GetHostingEnvironment(hostEnvironment) == HostingEnvironment.Production;
    }

    /// <summary>Whether <see cref="Protect"/> encrypts.</summary>
    public bool EncryptsOnWrite { get; }

    /// <summary>The value to hand the engine: encrypted when <see cref="EncryptsOnWrite"/>, otherwise as it is.</summary>
    public string Protect(string plaintext, WorkflowDataKind kind) =>
        EncryptsOnWrite ? Encrypt(plaintext, kind) : plaintext;

    /// <summary>
    /// The plain value of something the engine handed back: decrypted when it carries the <see cref="Marker"/>,
    /// otherwise as it is. Throws <see cref="WorkflowCallbackStateException"/> when an encrypted value cannot be read.
    /// </summary>
    public string Unprotect(string value, WorkflowDataKind kind) => IsEncrypted(value) ? Decrypt(value, kind) : value;

    public static bool IsEncrypted(string value) => value.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>
    /// <c>enc.v1.{base64url(code id)}.{base64url(nonce ‖ ciphertext ‖ tag)}</c>, AES-256-GCM under a key derived from
    /// the current signing code, with everything before the ciphertext as associated data.
    /// </summary>
    public string Encrypt(string plaintext, WorkflowDataKind kind)
    {
        AppCode code = _secretProvider.GetSigningSecret();
        string header = $"{Marker}{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(code.Id))}.";

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] sealedBytes = new byte[NonceSize + plainBytes.Length + TagSize];
        Span<byte> nonce = sealedBytes.AsSpan(0, NonceSize);
        Span<byte> ciphertext = sealedBytes.AsSpan(NonceSize, plainBytes.Length);
        Span<byte> tag = sealedBytes.AsSpan(NonceSize + plainBytes.Length, TagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(DeriveKey(code.Code, kind), TagSize);
        aes.Encrypt(nonce, plainBytes, ciphertext, tag, Encoding.UTF8.GetBytes(header));

        return header + Base64Url.EncodeToString(sealedBytes);
    }

    /// <summary>
    /// Reverses <see cref="Encrypt"/>. Throws <see cref="WorkflowCallbackStateException"/> on any failure (malformed
    /// value, unknown or expired code, wrong kind, tampering) without saying which.
    /// </summary>
    public string Decrypt(string value, WorkflowDataKind kind)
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
            using var aes = new AesGcm(DeriveKey(code.Code, kind), TagSize);
            aes.Decrypt(
                sealedBytes.AsSpan(0, NonceSize),
                sealedBytes.AsSpan(NonceSize, ciphertextLength),
                sealedBytes.AsSpan(NonceSize + ciphertextLength, TagSize),
                plainBytes,
                Encoding.UTF8.GetBytes(header)
            );
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new WorkflowCallbackStateException("Encrypted workflow data could not be decrypted.", ex);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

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
    /// HKDF-SHA256 over the app code, with the kind in the info. The signer keys HMAC with the code itself or an HMAC
    /// of it, so these keys are independent of every signing key.
    /// </summary>
    private static byte[] DeriveKey(string code, WorkflowDataKind kind)
    {
        string info = kind switch
        {
            WorkflowDataKind.CallbackState => "altinn:workflow-engine:encryption:v1:callback-state",
            WorkflowDataKind.CommandPayload => "altinn:workflow-engine:encryption:v1:command-payload",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(code),
            outputLength: 32,
            salt: [],
            info: Encoding.UTF8.GetBytes(info)
        );
    }
}

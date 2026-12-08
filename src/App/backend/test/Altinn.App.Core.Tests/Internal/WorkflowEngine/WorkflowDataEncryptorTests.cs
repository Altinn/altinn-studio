using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class WorkflowDataEncryptorTests
{
    private const string Plaintext =
        """{"instance":{"id":"1337/0f2ab3ee","instanceOwner":{"personNumber":"01017012345"}}}""";

    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AppCode _current = new()
    {
        Id = "code-2",
        Code = "current-code-long-enough-for-hmac",
        IssuedAt = _now.AddDays(-1),
        ExpiresAt = _now.AddDays(30),
    };

    private static readonly AppCode _previous = new()
    {
        Id = "code-1",
        Code = "previous-code-long-enough-for-hmac",
        IssuedAt = _now.AddDays(-60),
        ExpiresAt = _now.AddDays(1),
    };

    [Fact]
    public void Encrypt_ThenDecrypt_ReturnsThePlaintext()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current]);

        string encrypted = encryptor.Encrypt(Plaintext, WorkflowDataKind.CallbackState);

        Assert.StartsWith(WorkflowDataEncryptor.Marker, encrypted, StringComparison.Ordinal);
        Assert.DoesNotContain("01017012345", encrypted, StringComparison.Ordinal);
        Assert.DoesNotContain("1337", encrypted, StringComparison.Ordinal);
        Assert.Equal(Plaintext, encryptor.Decrypt(encrypted, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Encrypt_SamePlaintextTwice_GivesTheSameValue()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current]);

        Assert.Equal(
            encryptor.Encrypt(Plaintext, WorkflowDataKind.CommandPayload),
            encryptor.Encrypt(Plaintext, WorkflowDataKind.CommandPayload)
        );
    }

    [Fact]
    public void Encrypt_OtherPlaintextOrKind_GivesAnotherNonce()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current]);

        string[] nonces =
        [
            Nonce(encryptor.Encrypt(Plaintext, WorkflowDataKind.CommandPayload)),
            Nonce(encryptor.Encrypt(Plaintext + " ", WorkflowDataKind.CommandPayload)),
            Nonce(encryptor.Encrypt(Plaintext, WorkflowDataKind.CallbackState)),
        ];

        Assert.Equal(nonces.Length, nonces.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Decrypt_AsAnotherKind_Fails()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current]);
        string encrypted = encryptor.Encrypt(Plaintext, WorkflowDataKind.CommandPayload);

        Assert.Throws<WorkflowCallbackStateException>(() =>
            encryptor.Decrypt(encrypted, WorkflowDataKind.CallbackState)
        );
    }

    [Theory]
    [InlineData("tamper-ciphertext")]
    [InlineData("swap-code-id")]
    [InlineData("truncate")]
    [InlineData("not-base64url")]
    [InlineData("no-separator")]
    public void Decrypt_AlteredValue_Fails(string alteration)
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current, _previous]);
        string encrypted = encryptor.Encrypt(Plaintext, WorkflowDataKind.CallbackState);
        int separator = encrypted.IndexOf('.', WorkflowDataEncryptor.Marker.Length);
        string altered = alteration switch
        {
            "tamper-ciphertext" => encrypted[..^2] + (encrypted[^2] == 'A' ? 'B' : 'A') + encrypted[^1],
            "swap-code-id" => WorkflowDataEncryptor.Marker
                + Convert.ToBase64String("code-1"u8).TrimEnd('=')
                + encrypted[separator..],
            "truncate" => encrypted[..(separator + 10)],
            "not-base64url" => encrypted[..(separator + 1)] + "!!!!",
            "no-separator" => WorkflowDataEncryptor.Marker + "abc",
            _ => throw new ArgumentOutOfRangeException(nameof(alteration)),
        };

        Assert.Throws<WorkflowCallbackStateException>(() => encryptor.Decrypt(altered, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Decrypt_AfterRotation_ReadsWhatThePreviousCodeWrote()
    {
        string encrypted = Create(signing: _previous, validation: [_previous])
            .Encrypt(Plaintext, WorkflowDataKind.CallbackState);

        WorkflowDataEncryptor rotated = Create(signing: _current, validation: [_current, _previous]);

        Assert.Equal(Plaintext, rotated.Decrypt(encrypted, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Decrypt_CodeNoLongerListed_Fails()
    {
        string encrypted = Create(signing: _previous, validation: [_previous])
            .Encrypt(Plaintext, WorkflowDataKind.CallbackState);

        WorkflowDataEncryptor rotated = Create(signing: _current, validation: [_current]);

        Assert.Throws<WorkflowCallbackStateException>(() => rotated.Decrypt(encrypted, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Decrypt_CodeExpiredBeyondTheClockSkew_Fails()
    {
        string encrypted = Create(signing: _previous, validation: [_previous])
            .Encrypt(Plaintext, WorkflowDataKind.CallbackState);

        WorkflowDataEncryptor later = Create(
            signing: _current,
            validation: [_current, _previous],
            now: _previous.ExpiresAt + TimeSpan.FromMinutes(6)
        );

        Assert.Throws<WorkflowCallbackStateException>(() => later.Decrypt(encrypted, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Unprotect_PlainValue_PassesItThrough()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: true);

        Assert.Equal(Plaintext, encryptor.Unprotect(Plaintext, WorkflowDataKind.CommandPayload));
    }

    [Fact]
    public void Unprotect_EncryptedValue_DecryptsItWithEncryptionOff()
    {
        string encrypted = Create(signing: _current, validation: [_current], encrypt: true)
            .Protect(Plaintext, WorkflowDataKind.CommandPayload);
        WorkflowDataEncryptor off = Create(signing: _current, validation: [_current], encrypt: false);

        Assert.True(WorkflowDataEncryptor.IsEncrypted(encrypted));
        Assert.Equal(Plaintext, off.Unprotect(encrypted, WorkflowDataKind.CommandPayload));
    }

    [Fact]
    public void Protect_EncryptionOff_ReturnsThePlaintext()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: false);

        Assert.Equal(Plaintext, encryptor.Protect(Plaintext, WorkflowDataKind.CallbackState));
    }

    [Fact]
    public void Encrypt_UsesANewCodeOnlyOnceItHasSettled()
    {
        AppCode fresh = new()
        {
            Id = "code-3",
            Code = "fresh-code-long-enough-for-hmac",
            IssuedAt = _now.AddMinutes(-30),
            ExpiresAt = _now.AddDays(365),
        };

        string beforeSettled = Create(signing: fresh, validation: [fresh, _current])
            .Encrypt(Plaintext, WorkflowDataKind.CommandPayload);
        string afterSettled = Create(
                signing: fresh,
                validation: [fresh, _current],
                now: fresh.IssuedAt + WorkflowDataEncryptor.CodeSettleTime
            )
            .Encrypt(Plaintext, WorkflowDataKind.CommandPayload);

        Assert.Equal(_current.Id, CodeId(beforeSettled));
        Assert.Equal(fresh.Id, CodeId(afterSettled));
    }

    [Fact]
    public void Encrypt_OnlyCodeNotSettledYet_UsesTheSigningCode()
    {
        AppCode fresh = new()
        {
            Id = "code-1",
            Code = "only-code-long-enough-for-hmac",
            IssuedAt = _now.AddMinutes(-1),
            ExpiresAt = _now.AddDays(365),
        };

        string encrypted = Create(signing: fresh, validation: [fresh])
            .Encrypt(Plaintext, WorkflowDataKind.CallbackState);

        Assert.Equal(fresh.Id, CodeId(encrypted));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EarlierWriters_IncludeEveryOtherWayARecentPodWrote(bool encrypt)
    {
        WorkflowDataEncryptor encryptor = Create(
            signing: _current,
            validation: [_current, _previous],
            encrypt: encrypt
        );
        string mine = encryptor.Protect(Plaintext, WorkflowDataKind.CommandPayload);
        string[] others =
        [
            Plaintext,
            Create(signing: _current, validation: [_current]).Encrypt(Plaintext, WorkflowDataKind.CommandPayload),
            Create(signing: _previous, validation: [_previous]).Encrypt(Plaintext, WorkflowDataKind.CommandPayload),
        ];

        string[] written =
        [
            .. encryptor.EarlierWriters().Select(w => w.Protect(Plaintext, WorkflowDataKind.CommandPayload)),
        ];

        Assert.DoesNotContain(mine, written);
        Assert.Equal(others.Where(o => o != mine).Order(StringComparer.Ordinal), written.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("enc.v1.hello")]
    [InlineData("enc.v1.a.b")]
    public void Protect_EncryptionOff_ValueThatLooksEncrypted_ReadsBackUnchanged(string plaintext)
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: false);

        string sent = encryptor.Protect(plaintext, WorkflowDataKind.MailboxDelivery);

        Assert.NotEqual(plaintext, sent);
        Assert.Equal(plaintext, encryptor.Unprotect(sent, WorkflowDataKind.MailboxDelivery));
    }

    [Theory]
    [InlineData("Production", null, true)]
    [InlineData("prod-norway", null, true)]
    [InlineData("Staging", null, false)]
    [InlineData("tt02", null, false)]
    [InlineData("Development", null, false)]
    [InlineData("Production", false, false)]
    [InlineData("Staging", true, true)]
    [InlineData("Development", true, true)]
    public void EncryptsOnWrite_FollowsTheSettingAndOtherwiseTheEnvironment(
        string environment,
        bool? setting,
        bool expected
    )
    {
        var encryptor = new WorkflowDataEncryptor(
            Mock.Of<IWorkflowCallbackSecretProvider>(),
            Options.Create(new AppSettings { EncryptWorkflowEngineData = setting }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == environment)
        );

        Assert.Equal(expected, encryptor.EncryptsOnWrite);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToStepRequest_EncryptsThePayloadOnlyWhenSetTo(bool encrypt)
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: encrypt);
        var payload = new ProcessTaskStagePayload(StageIndex: 2);
        var instanceGuid = Guid.NewGuid();

        StepRequest step = new PlannedStep
        {
            CommandKey = StartTask.Key,
            OperationId = StartTask.Key,
            Payload = payload,
        }.ToStepRequest(new ProcessStepOptionsResolver([]), encryptor, instanceGuid);

        string sent = Assert.IsType<string>(step.Command.Data?.Deserialize<AppCommandData>()?.Payload);
        Assert.Equal(encrypt, WorkflowDataEncryptor.IsEncrypted(sent));
        Assert.Equal(
            payload,
            CommandPayloadSerializer.Deserialize<CommandRequestPayload>(
                encryptor.Unprotect(
                    sent,
                    WorkflowDataKind.CommandPayload,
                    WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, StartTask.Key)
                )
            )
        );
    }

    [Fact]
    public void ToStepRequest_EncryptedPayload_DecryptsOnlyForItsInstanceAndCommand()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: true);
        var instanceGuid = Guid.NewGuid();
        StepRequest step = new PlannedStep
        {
            CommandKey = StartTask.Key,
            OperationId = StartTask.Key,
            Payload = new ProcessTaskStagePayload(StageIndex: 2),
        }.ToStepRequest(new ProcessStepOptionsResolver([]), encryptor, instanceGuid);
        string sent = Assert.IsType<string>(step.Command.Data?.Deserialize<AppCommandData>()?.Payload);

        Assert.Throws<WorkflowCallbackStateException>(() =>
            encryptor.Unprotect(
                sent,
                WorkflowDataKind.CommandPayload,
                WorkflowDataEncryptor.CommandPayloadBinding(Guid.NewGuid(), StartTask.Key)
            )
        );
        Assert.Throws<WorkflowCallbackStateException>(() =>
            encryptor.Unprotect(
                sent,
                WorkflowDataKind.CommandPayload,
                WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, CommitProcessState.Key)
            )
        );
    }

    [Fact]
    public void CommandPayloadBinding_CommandKeyBoundaryIsUnambiguous()
    {
        var instanceGuid = Guid.NewGuid();

        Assert.NotEqual(
            WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, "a:1:b"),
            WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, "a") + ":1:b"
        );
    }

    [Fact]
    public void ToStepRequest_SamePayloadTwice_SendsTheSameCommand()
    {
        WorkflowDataEncryptor encryptor = Create(signing: _current, validation: [_current], encrypt: true);
        var step = new PlannedStep
        {
            CommandKey = StartTask.Key,
            OperationId = StartTask.Key,
            Payload = new ProcessTaskStagePayload(StageIndex: 2),
        };
        var resolver = new ProcessStepOptionsResolver([]);
        var instanceGuid = Guid.NewGuid();

        Assert.Equal(
            JsonSerializer.Serialize(step.ToStepRequest(resolver, encryptor, instanceGuid).Command),
            JsonSerializer.Serialize(step.ToStepRequest(resolver, encryptor, instanceGuid).Command)
        );
    }

    private static string CodeId(string encrypted)
    {
        int separator = encrypted.IndexOf('.', WorkflowDataEncryptor.Marker.Length);
        return System.Text.Encoding.UTF8.GetString(
            System.Buffers.Text.Base64Url.DecodeFromChars(
                encrypted.AsSpan(WorkflowDataEncryptor.Marker.Length, separator - WorkflowDataEncryptor.Marker.Length)
            )
        );
    }

    private static string Nonce(string encrypted)
    {
        string sealedPart = encrypted[(encrypted.LastIndexOf('.') + 1)..];
        return Convert.ToHexString(System.Buffers.Text.Base64Url.DecodeFromChars(sealedPart).AsSpan(0, 12));
    }

    private static WorkflowDataEncryptor Create(
        AppCode signing,
        IReadOnlyList<AppCode> validation,
        bool? encrypt = null,
        DateTimeOffset? now = null
    )
    {
        var secretProvider = new Mock<IWorkflowCallbackSecretProvider>(MockBehavior.Strict);
        secretProvider.Setup(x => x.GetSigningSecret()).Returns(signing);
        secretProvider.Setup(x => x.GetValidationSecrets()).Returns(validation);
        return new WorkflowDataEncryptor(
            secretProvider.Object,
            Options.Create(new AppSettings { EncryptWorkflowEngineData = encrypt }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development),
            new FakeTimeProvider(now ?? _now)
        );
    }
}

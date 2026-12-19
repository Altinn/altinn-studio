using System.Text;
using Altinn.App.Core.Features.Correspondence.Builder;
using Altinn.App.Core.Features.Correspondence.Models;
using Altinn.App.Core.Models;
using Altinn.Platform.Register.Models;

namespace Altinn.App.Core.Tests.Features.Correspondence.Builder;

public class CorrespondenceBuilderTests
{
    [Fact]
    public void Build_WithOnlyRequiredProperties_ShouldReturnValidCorrespondence()
    {
        // Arrange
        OrganizationNumber sender = TestHelpers.GetOrganizationNumber(1);
        IReadOnlyList<OrganizationOrPersonIdentifier> recipients =
        [
            OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1)),
            OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(2)),
        ];
        string resourceId = "resource-id";
        string sendersReference = "sender-reference";
        string contentTitle = "content-title";
        LanguageCode<Iso6391> contentLanguage = LanguageCode<Iso6391>.Parse("no");
        string contentSummary = "content-summary";
        string contentBody = "content-body";

        var builder = CorrespondenceRequestBuilder
            .Create()
            .WithResourceId(resourceId)
            .WithSendersReference(sendersReference)
            .WithRecipients(recipients)
            .WithContent(contentLanguage, contentTitle, contentSummary, contentBody);

        // Act
        var correspondence = builder.Build();

        // Assert
        Assert.NotNull(correspondence);
        Assert.Equal("resource-id", correspondence.ResourceId);
        Assert.Equal("sender-reference", correspondence.SendersReference);
        Assert.Equivalent(recipients, correspondence.Recipients, strict: true);
        Assert.Equal(contentTitle, correspondence.Content.Title);
        Assert.Equal(contentLanguage, correspondence.Content.Language);
        Assert.Equal(contentSummary, correspondence.Content.Summary);
        Assert.Equal(contentBody, correspondence.Content.Body);
    }

    [Fact]
    public void Build_WithAllProperties_ShouldReturnValidCorrespondence()
    {
        // Arrange
        var sender = TestHelpers.GetOrganizationNumber(1);
        var recipient = OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(2));
        var data = new
        {
            sender,
            recipient,
            messageSender = "message-sender",
            resourceId = "resource-id",
            sendersReference = "senders-ref",
            dueDateTime = DateTimeOffset.Now.AddDays(30),
            allowDeleteAfter = DateTimeOffset.Now.AddDays(60),
            ignoreReservation = true,
            isConfirmationNeeded = true,
            requestedPublishTime = DateTimeOffset.Now.AddSeconds(45),
            propertyList = new Dictionary<string, string> { ["prop1"] = "value1", ["prop2"] = "value2" },
            content = new
            {
                title = "content-title",
                language = LanguageCode<Iso6391>.Parse("en"),
                summary = "content-summary",
                body = "content-body",
            },
            notification = new
            {
                template = CorrespondenceNotificationTemplate.GenericAltinnMessage,
                emailSubject = "email-subject-1",
                emailBody = "email-body-1",
                smsBody = "sms-body-1",
                reminderEmailSubject = "reminder-email-subject-1",
                reminderEmailBody = "reminder-email-body-1",
                reminderSmsBody = "reminder-sms-body-1",
                sendersReference = "notification-senders-ref-1",
                sendReminder = true,
                notificationChannel = CorrespondenceNotificationChannel.EmailPreferred,
                reminderNotificationChannel = CorrespondenceNotificationChannel.SmsPreferred,
            },
            attachments = new[]
            {
                new
                {
                    sender,
                    filename = "file-1.txt",
                    name = "File 1",
                    sendersReference = "1234-1",
                    dataType = "text/plain",
                    data = "attachment-data-1",
                    isEncrypted = false,
                },
                new
                {
                    sender,
                    filename = "file-2.txt",
                    name = "File 2",
                    sendersReference = "1234-2",
                    dataType = "text/plain",
                    data = "attachment-data-2",
                    isEncrypted = true,
                },
                new
                {
                    sender,
                    filename = "file-3.txt",
                    name = "File 3",
                    sendersReference = "1234-3",
                    dataType = "text/plain",
                    data = "attachment-data-3",
                    isEncrypted = false,
                },
            },
            existingAttachments = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() },
            externalReferences = new[]
            {
                new { type = CorrespondenceReferenceType.Generic, value = "ref-1" },
                new { type = CorrespondenceReferenceType.AltinnAppInstance, value = "ref-2" },
                new { type = CorrespondenceReferenceType.DialogportenDialogId, value = "ref-3" },
                new { type = CorrespondenceReferenceType.DialogportenProcessId, value = "ref-4" },
                new { type = CorrespondenceReferenceType.AltinnBrokerFileTransfer, value = "ref-5" },
            },
            replyOptions = new[]
            {
                new { url = "reply-url-1", text = "reply-text-1" },
                new { url = "reply-url-2", text = "reply-text-2" },
            },
        };

        var builder = CorrespondenceRequestBuilder
            .Create()
            .WithResourceId(data.resourceId)
            .WithSendersReference(data.sendersReference)
            .WithRecipient(data.recipient)
            .WithContent(
                CorrespondenceContentBuilder
                    .Create()
                    .WithLanguage(data.content.language)
                    .WithTitle(data.content.title)
                    .WithSummary(data.content.summary)
                    .WithBody(data.content.body)
            )
            .WithNotification(
                CorrespondenceNotificationBuilder
                    .Create()
                    .WithNotificationTemplate(data.notification.template)
                    .WithEmailSubject(data.notification.emailSubject)
                    .WithEmailBody(data.notification.emailBody)
                    .WithSmsBody(data.notification.smsBody)
                    .WithReminderEmailSubject(data.notification.reminderEmailSubject)
                    .WithReminderEmailBody(data.notification.reminderEmailBody)
                    .WithReminderSmsBody(data.notification.reminderSmsBody)
                    .WithSendersReference(data.notification.sendersReference)
                    .WithSendReminder(data.notification.sendReminder)
                    .WithNotificationChannel(data.notification.notificationChannel)
                    .WithReminderNotificationChannel(data.notification.reminderNotificationChannel)
                    .WithRecipientOverride(
                        CorrespondenceNotificationOverrideBuilder
                            .Create()
                            .WithOrganizationNumber(data.recipient.Value)
                            .Build()
                    )
            )
            .WithDueDateTime(data.dueDateTime)
            .WithMessageSender(data.messageSender)
            .WithIgnoreReservation(data.ignoreReservation)
            .WithIsConfirmationNeeded(data.isConfirmationNeeded)
            .WithRequestedPublishTime(data.requestedPublishTime)
            .WithPropertyList(data.propertyList)
            .WithAttachment(
                CorrespondenceAttachmentBuilder
                    .Create()
                    .WithFilename(data.attachments[0].filename)
                    .WithSendersReference(data.attachments[0].sendersReference)
                    .WithData(new MemoryStream(Encoding.UTF8.GetBytes(data.attachments[0].data)))
                    .WithIsEncrypted(data.attachments[0].isEncrypted)
            )
            .WithAttachment(
                new CorrespondenceAttachment
                {
                    Filename = data.attachments[1].filename,
                    SendersReference = data.attachments[1].sendersReference,
                    Data = new MemoryStream(Encoding.UTF8.GetBytes(data.attachments[1].data)),
                    IsEncrypted = data.attachments[1].isEncrypted,
                }
            )
            .WithAttachments([
                new CorrespondenceAttachment
                {
                    Filename = data.attachments[2].filename,
                    SendersReference = data.attachments[2].sendersReference,
                    Data = new MemoryStream(Encoding.UTF8.GetBytes(data.attachments[2].data)),
                    IsEncrypted = data.attachments[2].isEncrypted,
                },
            ])
            .WithExistingAttachment(data.existingAttachments[0])
            .WithExistingAttachments(data.existingAttachments.Skip(1).ToList())
            .WithExternalReference(data.externalReferences[0].type, data.externalReferences[0].value)
            .WithExternalReferences(
                data.externalReferences.Skip(1)
                    .Select(x => new CorrespondenceExternalReference
                    {
                        ReferenceType = x.type,
                        ReferenceValue = x.value,
                    })
                    .ToList()
            )
            .WithReplyOption(data.replyOptions[0].url, data.replyOptions[0].text)
            .WithReplyOptions([
                new CorrespondenceReplyOption
                {
                    LinkUrl = data.replyOptions[1].url,
                    LinkText = data.replyOptions[1].text,
                },
            ]);

        // Act
        var correspondence = builder.Build();

        // Assert
        Assert.NotNull(correspondence);
        Assert.NotNull(correspondence.Content);
        Assert.NotNull(correspondence.Content.Attachments);
        Assert.NotNull(correspondence.Notification);
        Assert.NotNull(correspondence.ExternalReferences);
        Assert.NotNull(correspondence.ReplyOptions);

        Assert.Equal(data.resourceId, correspondence.ResourceId);
        Assert.Equal(data.sendersReference, correspondence.SendersReference);
        Assert.Equivalent(
            new OrganizationOrPersonIdentifier[] { data.recipient },
            correspondence.Recipients,
            strict: true
        );
        Assert.Equal(data.dueDateTime, correspondence.DueDateTime);
        Assert.Equal(data.ignoreReservation, correspondence.IgnoreReservation);
        Assert.Equal(data.isConfirmationNeeded, correspondence.IsConfirmationNeeded);
        Assert.Equal(data.requestedPublishTime, correspondence.RequestedPublishTime);
        Assert.Equivalent(data.propertyList, correspondence.PropertyList, strict: true);
        Assert.Equal(data.messageSender, correspondence.MessageSender);

        Assert.Equal(data.content.title, correspondence.Content.Title);
        Assert.Equal(data.content.language, correspondence.Content.Language);
        Assert.Equal(data.content.summary, correspondence.Content.Summary);
        Assert.Equal(data.content.body, correspondence.Content.Body);
        Assert.Equal(data.attachments.Length, correspondence.Content.Attachments.Count);
        for (int i = 0; i < data.attachments.Length; i++)
        {
            Assert.Equal(data.attachments[i].filename, correspondence.Content.Attachments[i].Filename);
            Assert.Equal(data.attachments[i].isEncrypted, correspondence.Content.Attachments[i].IsEncrypted);
            Assert.Equal(data.attachments[i].sendersReference, correspondence.Content.Attachments[i].SendersReference);
            using var ms = new MemoryStream();
            correspondence.Content.Attachments[i].Data.CopyTo(ms);
            Assert.Equal(data.attachments[i].data, Encoding.UTF8.GetString(ms.ToArray()));
        }

        Assert.Equal(data.notification.template, correspondence.Notification.NotificationTemplate);
        Assert.Equal(data.notification.emailSubject, correspondence.Notification.EmailSubject);
        Assert.Equal(data.notification.emailBody, correspondence.Notification.EmailBody);
        Assert.Equal(data.notification.smsBody, correspondence.Notification.SmsBody);
        Assert.Equal(data.notification.reminderEmailSubject, correspondence.Notification.ReminderEmailSubject);
        Assert.Equal(data.notification.reminderEmailBody, correspondence.Notification.ReminderEmailBody);
        Assert.Equal(data.notification.reminderSmsBody, correspondence.Notification.ReminderSmsBody);
        Assert.Equal(data.notification.sendersReference, correspondence.Notification.SendersReference);
        Assert.Equal(data.notification.sendReminder, correspondence.Notification.SendReminder);
        Assert.Equal(data.notification.notificationChannel, correspondence.Notification.NotificationChannel);
        Assert.Equal(
            data.notification.reminderNotificationChannel,
            correspondence.Notification.ReminderNotificationChannel
        );
        Assert.Single(correspondence.Notification.CustomRecipients!);
        Assert.NotNull(correspondence.Notification.CustomRecipients![0].OrganizationNumber);

        Assert.Equal(data.recipient.Value, correspondence.Notification.CustomRecipients[0].OrganizationNumber);

        Assert.Equivalent(data.existingAttachments, correspondence.ExistingAttachments, strict: true);

        Assert.Equal(data.externalReferences.Length, correspondence.ExternalReferences.Count);
        for (int i = 0; i < data.externalReferences.Length; i++)
        {
            Assert.Equal(data.externalReferences[i].type, correspondence.ExternalReferences[i].ReferenceType);
            Assert.Equal(data.externalReferences[i].value, correspondence.ExternalReferences[i].ReferenceValue);
        }

        Assert.Equal(data.replyOptions.Length, correspondence.ReplyOptions.Count);
        for (int i = 0; i < data.replyOptions.Length; i++)
        {
            Assert.Equal(data.replyOptions[i].url, correspondence.ReplyOptions[i].LinkUrl);
            Assert.Equal(data.replyOptions[i].text, correspondence.ReplyOptions[i].LinkText);
        }
    }

    [Fact]
    public void Builder_UpdatesAndOverwritesValuesCorrectly()
    {
        // Arrange
        var orgParty = new Party { OrgNumber = TestHelpers.GetOrganizationNumber(4).ToString() };
        var personParty = new Party { SSN = TestHelpers.GetNationalIdentityNumber(5).ToString() };

        var builder = CorrespondenceRequestBuilder
            .Create()
            .WithResourceId("resourceId-1")
            .WithSendersReference("sender-reference-1")
            .WithRecipient(OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1)))
            .WithContent(
                CorrespondenceContentBuilder
                    .Create()
                    .WithLanguage(LanguageCode<Iso6391>.Parse("no"))
                    .WithTitle("content-title-1")
                    .WithSummary("content-summary-1")
                    .WithBody("content-body-1")
            )
            .WithDueDateTime(DateTimeOffset.UtcNow.AddDays(1))
            .WithNotification(
                CorrespondenceNotificationBuilder
                    .Create()
                    .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
                    .WithEmailBody("email-body-1")
            )
            .WithReplyOption("url1", "text1")
            .WithExternalReference(CorrespondenceReferenceType.Generic, "aaa")
            .WithPropertyList(new Dictionary<string, string> { ["prop1"] = "value1", ["prop2"] = "value2" })
            .WithExistingAttachment(Guid.Parse("a3ac4826-5873-4ecb-9fe7-dc4cfccd0afa"))
            .WithRequestedPublishTime(DateTime.Today)
            .WithIgnoreReservation(true)
            .WithIsConfirmationNeeded(true);

        builder.WithResourceId("resourceId-2");
        builder.WithSendersReference("sender-reference-2");
        builder.WithRecipient(TestHelpers.GetOrganizationNumber(2).Get(OrganizationNumberFormat.International));
        builder.WithRecipient(TestHelpers.GetOrganizationNumber(3));
        builder.WithRecipients([
            OrganizationOrPersonIdentifier.Parse(orgParty),
            OrganizationOrPersonIdentifier.Parse(personParty),
        ]);
        builder.WithRecipients([
            TestHelpers.GetOrganizationNumber(6).Get(OrganizationNumberFormat.Local),
            TestHelpers.GetNationalIdentityNumber(7).Value,
        ]);
        builder.WithDueDateTime(DateTimeOffset.UtcNow.AddDays(2));
        builder.WithContent("en", "content-title-2", "content-summary-2", "content-body-2");
        builder.WithNotification(
            CorrespondenceNotificationBuilder
                .Create()
                .WithNotificationTemplate(CorrespondenceNotificationTemplate.CustomMessage)
                .WithEmailBody("email-body-2")
        );
        builder.WithExternalReference(CorrespondenceReferenceType.Generic, "aaa");
        builder.WithExternalReference(
            new CorrespondenceExternalReference
            {
                ReferenceType = CorrespondenceReferenceType.AltinnAppInstance,
                ReferenceValue = "bbb",
            }
        );
        builder.WithExternalReferences([
            new CorrespondenceExternalReference
            {
                ReferenceType = CorrespondenceReferenceType.DialogportenProcessId,
                ReferenceValue = "ccc",
            },
        ]);
        builder.WithReplyOption("url2", "text2");
        builder.WithReplyOption(new CorrespondenceReplyOption { LinkUrl = "url3", LinkText = "text3" });
        builder.WithReplyOptions([new CorrespondenceReplyOption { LinkUrl = "url4", LinkText = "text4" }]);
        builder.WithPropertyList(new Dictionary<string, string> { ["prop2"] = "value2-redux", ["prop3"] = "value3" });
        builder.WithExistingAttachment(Guid.Parse("eeb67483-7d6d-40dc-9861-3fc1beff7608"));
        builder.WithExistingAttachments([Guid.Parse("9a12dfd9-6c70-489c-8b3d-77bb188c64b3")]);
        builder.WithRequestedPublishTime(DateTime.Today.AddDays(1));
        builder.WithIgnoreReservation(false);
        builder.WithIsConfirmationNeeded(false);

        // Act
        var correspondence = builder.Build();

        // Assert
        Assert.NotNull(correspondence);
        Assert.NotNull(correspondence.Notification);

        Assert.Equal("resourceId-2", correspondence.ResourceId);
        // Assert.Equal(TestHelpers.GetOrganizationNumber(2), correspondence.Sender); Builder mapping removed, sender is now determined from resource registry
        Assert.Equal("sender-reference-2", correspondence.SendersReference);
        Assert.NotNull(correspondence.DueDateTime);
        Assert.Equal(DateTimeOffset.UtcNow.AddDays(2).Date, correspondence.DueDateTime.Value.Date);
        Assert.Equal(7, correspondence.Recipients.Count);
        Assert.Equivalent(
            new string[]
            {
                TestHelpers.GetOrganizationNumber(1).ToString(),
                TestHelpers.GetOrganizationNumber(2).ToString(),
                TestHelpers.GetOrganizationNumber(3).ToString(),
                TestHelpers.GetOrganizationNumber(4).ToString(),
                TestHelpers.GetNationalIdentityNumber(5).ToString(),
                TestHelpers.GetOrganizationNumber(6).ToString(),
                TestHelpers.GetNationalIdentityNumber(7).ToString(),
            },
            correspondence.Recipients.Select(x => x.ToString()),
            strict: true
        );
        Assert.Equal("content-title-2", correspondence.Content.Title);
        Assert.Equal(LanguageCode<Iso6391>.Parse("en"), correspondence.Content.Language);
        Assert.Equal("content-summary-2", correspondence.Content.Summary);
        Assert.Equal("content-body-2", correspondence.Content.Body);
        Assert.Equal(
            CorrespondenceNotificationTemplate.CustomMessage,
            correspondence.Notification.NotificationTemplate
        );
        Assert.Equal("email-body-2", correspondence.Notification.EmailBody);
        Assert.Equivalent(
            new CorrespondenceExternalReference[]
            {
                new CorrespondenceExternalReference
                {
                    ReferenceType = CorrespondenceReferenceType.Generic,
                    ReferenceValue = "aaa",
                },
                new CorrespondenceExternalReference
                {
                    ReferenceType = CorrespondenceReferenceType.Generic,
                    ReferenceValue = "aaa",
                },
                new CorrespondenceExternalReference
                {
                    ReferenceType = CorrespondenceReferenceType.AltinnAppInstance,
                    ReferenceValue = "bbb",
                },
                new CorrespondenceExternalReference
                {
                    ReferenceType = CorrespondenceReferenceType.DialogportenProcessId,
                    ReferenceValue = "ccc",
                },
            },
            correspondence.ExternalReferences,
            strict: true
        );
        Assert.Equivalent(
            new CorrespondenceReplyOption[]
            {
                new CorrespondenceReplyOption { LinkUrl = "url1", LinkText = "text1" },
                new CorrespondenceReplyOption { LinkUrl = "url2", LinkText = "text2" },
                new CorrespondenceReplyOption { LinkUrl = "url3", LinkText = "text3" },
                new CorrespondenceReplyOption { LinkUrl = "url4", LinkText = "text4" },
            },
            correspondence.ReplyOptions,
            strict: true
        );
        Assert.Equivalent(
            new Dictionary<string, string>
            {
                ["prop1"] = "value1",
                ["prop2"] = "value2-redux",
                ["prop3"] = "value3",
            },
            correspondence.PropertyList,
            strict: true
        );
        Assert.Equivalent(
            new string[]
            {
                "a3ac4826-5873-4ecb-9fe7-dc4cfccd0afa",
                "eeb67483-7d6d-40dc-9861-3fc1beff7608",
                "9a12dfd9-6c70-489c-8b3d-77bb188c64b3",
            },
            correspondence.ExistingAttachments!.Select(x => x.ToString()),
            strict: true
        );
        Assert.NotNull(correspondence.RequestedPublishTime);
        Assert.Equal(DateTime.Today.AddDays(1), correspondence.RequestedPublishTime.Value.Date);
        Assert.False(correspondence.IgnoreReservation);
        Assert.False(correspondence.IsConfirmationNeeded);
    }

    [Fact]
    public void Builder_ValueTypeOverloads_ValidateInput()
    {
        // Arrange
        var baseBuilder = CorrespondenceRequestBuilder
            .Create()
            .WithResourceId("resourceId-1")
            .WithSendersReference("sender-reference-1")
            .WithRecipient(TestHelpers.GetOrganizationNumber(1))
            .WithContent(
                CorrespondenceContentBuilder
                    .Create()
                    .WithLanguage(LanguageCode<Iso6391>.Parse("no"))
                    .WithTitle("content-title-1")
                    .WithSummary("content-summary-1")
                    .WithBody("content-body-1")
            );

        // Act
        var act1 = () =>
        {
            baseBuilder.WithRecipient("123456789");
        };
        var act2 = () =>
        {
            CorrespondenceContentBuilder.Create().WithLanguage("nope");
        };

        // Assert
        Assert.ThrowsAny<FormatException>(act1);
        Assert.ThrowsAny<FormatException>(act2);
    }

    [Fact]
    public void NotificationBuilder_RecipientOverrides_AccumulateAcrossChainedCalls()
    {
        // Arrange
        var org = TestHelpers.GetOrganizationNumber(1);
        var nin = TestHelpers.GetNationalIdentityNumber(0);

        // Act: mix all four entry points on one builder
        var notification = CorrespondenceNotificationBuilder
            .Create()
            .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
            .WithRecipientOverride(new CorrespondenceNotificationRecipient { EmailAddress = "a@example.com" })
            .WithRecipientOverride(CorrespondenceNotificationOverrideBuilder.Create().WithOrganizationNumber(org))
            .WithRecipientOverrideIfConfigured(null)
            .WithRecipientOverrideIfConfigured(new CorrespondenceNotificationRecipient { MobileNumber = "+4799999999" })
            .WithRecipientOverrides([new CorrespondenceNotificationRecipient { NationalIdentityNumber = nin }])
            .Build();

        // Assert: order preserved, the null skipped
        Assert.Equal(4, notification.CustomRecipients!.Count);
        Assert.Equal("a@example.com", notification.CustomRecipients![0].EmailAddress);
        Assert.Equal(org, notification.CustomRecipients[1].OrganizationNumber);
        Assert.Equal("+4799999999", notification.CustomRecipients[2].MobileNumber);
        Assert.Equal(nin, notification.CustomRecipients[3].NationalIdentityNumber);
    }

    [Fact]
    public void NotificationBuilder_NoRecipientOverride_LeavesCustomRecipientsNull()
    {
        var notification = CorrespondenceNotificationBuilder
            .Create()
            .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
            .WithRecipientOverrideIfConfigured(null)
            .Build();

        Assert.Null(notification.CustomRecipients);
    }

    [Fact]
    public void Builders_Build_SnapshotsCollections_SoLaterCallsDoNotMutateBuiltObjects()
    {
        // Arrange: a builder that is reused after Build(), for both the notification and the request
        var notificationBuilder = CorrespondenceNotificationBuilder
            .Create()
            .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
            .WithRecipientOverride(new CorrespondenceNotificationRecipient { EmailAddress = "first@example.com" });

        var requestBuilder = CorrespondenceRequestBuilder
            .Create()
            .WithResourceId("resource-id")
            .WithSendersReference("senders-ref")
            .WithRecipient(TestHelpers.GetOrganizationNumber(1))
            .WithContent(LanguageCode<Iso6391>.Parse("no"), "title", "summary", "body")
            .WithExternalReference(CorrespondenceReferenceType.Generic, "ref-1")
            .WithReplyOption("https://example.com/1", "Link 1")
            .WithExistingAttachment(Guid.NewGuid())
            .WithPropertyList(new Dictionary<string, string> { ["a"] = "1" })
            .WithAttachment(
                CorrespondenceAttachmentBuilder
                    .Create()
                    .WithFilename("early.txt")
                    .WithSendersReference("early-ref")
                    .WithData(new MemoryStream("early"u8.ToArray()))
            );

        var notification = notificationBuilder.Build();
        var request = requestBuilder.Build();

        // Act: keep building on the same builders
        notificationBuilder.WithRecipientOverride(
            new CorrespondenceNotificationRecipient { EmailAddress = "second@example.com" }
        );
        requestBuilder
            .WithExternalReference(CorrespondenceReferenceType.Generic, "ref-2")
            .WithReplyOption("https://example.com/2", "Link 2")
            .WithExistingAttachment(Guid.NewGuid())
            .WithPropertyList(new Dictionary<string, string> { ["b"] = "2" })
            .WithAttachment(
                CorrespondenceAttachmentBuilder
                    .Create()
                    .WithFilename("late.txt")
                    .WithSendersReference("late-ref")
                    .WithData(new MemoryStream("late"u8.ToArray()))
            );
        requestBuilder.WithRecipient(TestHelpers.GetOrganizationNumber(2));

        // Assert: the already-built objects are untouched
        Assert.Single(notification.CustomRecipients!);
        Assert.Equal("first@example.com", notification.CustomRecipients![0].EmailAddress);

        Assert.Single(request.ExternalReferences!);
        Assert.Single(request.ReplyOptions!);
        Assert.Single(request.ExistingAttachments!);
        Assert.Single(request.Recipients);
        Assert.Single(request.Content.Attachments!);
        Assert.Single(request.PropertyList!);
        Assert.DoesNotContain("b", request.PropertyList!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotificationBuilder_OverrideRegisteredContactInformation_RoundTrips(bool overrideRegistered)
    {
        var notification = CorrespondenceNotificationBuilder
            .Create()
            .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
            .WithRecipientOverride(new CorrespondenceNotificationRecipient { EmailAddress = "a@example.com" })
            .WithOverrideRegisteredContactInformation(overrideRegistered)
            .Build();

        Assert.Equal(overrideRegistered, notification.OverrideRegisteredContactInformation);
    }

    [Fact]
    public void NotificationBuilder_OverrideRegisteredContactInformation_DefaultsToFalse()
    {
        var notification = CorrespondenceNotificationBuilder
            .Create()
            .WithNotificationTemplate(CorrespondenceNotificationTemplate.GenericAltinnMessage)
            .WithRecipientOverride(new CorrespondenceNotificationRecipient { EmailAddress = "a@example.com" })
            .Build();

        Assert.False(notification.OverrideRegisteredContactInformation);
    }

    [Fact]
    public void Builder_IdempotentKey_RoundTripsAndDefaultsToNull()
    {
        var key = Guid.NewGuid();

        CorrespondenceRequest Build(bool withKey)
        {
            var builder = CorrespondenceRequestBuilder
                .Create()
                .WithResourceId("resource-id")
                .WithSendersReference("senders-ref")
                .WithRecipient(TestHelpers.GetOrganizationNumber(1))
                .WithContent(LanguageCode<Iso6391>.Parse("no"), "title", "summary", "body");
            return withKey ? builder.WithIdempotentKey(key).Build() : builder.Build();
        }

        Assert.Equal(key, Build(withKey: true).IdempotentKey);
        Assert.Null(Build(withKey: false).IdempotentKey);
    }
}

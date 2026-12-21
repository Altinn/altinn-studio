using Altinn.App.Core.Features.Correspondence.Exceptions;
using Altinn.App.Core.Features.Correspondence.Models;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Features.Correspondence.Models;

public class CorrespondenceRequestTests
{
    [Fact]
    public void Validate_ValidatesUniqueRecipients()
    {
        // Arrange
        var correspondence = new CorrespondenceRequest
        {
            ResourceId = "resource-id",
            SendersReference = "senders-reference",
            Recipients =
            [
                OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1)),
                OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1)),
            ],
            Content = new CorrespondenceContent
            {
                Title = "title",
                Body = "body",
                Summary = "summary",
                Language = LanguageCode<Iso6391>.Parse("no"),
            },
        };

        // Act
        var act = () => correspondence.Validate();

        // Assert
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(act);
        Assert.StartsWith("Duplicate recipients found ", ex.Message);
    }

    [Fact]
    public void Validate_ValidatesConfirmationAndDueDate()
    {
        // Arrange
        var correspondence = new CorrespondenceRequest
        {
            ResourceId = "resource-id",
            SendersReference = "senders-reference",
            IsConfirmationNeeded = true,
            Recipients = [OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1))],
            Content = new CorrespondenceContent
            {
                Title = "title",
                Body = "body",
                Summary = "summary",
                Language = LanguageCode<Iso6391>.Parse("no"),
            },
        };

        // Act
        var act = () => correspondence.Validate();

        // Assert
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(act);
        Assert.Matches("^When.*set.*required$", ex.Message);
    }

    [Fact]
    public void Validate_ValidatesNoDatesInThePast()
    {
        // Arrange
        var baseCorrespondence = new CorrespondenceRequest
        {
            ResourceId = "resource-id",
            SendersReference = "senders-reference",
            Recipients = [OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1))],
            Content = new CorrespondenceContent
            {
                Title = "title",
                Body = "body",
                Summary = "summary",
                Language = LanguageCode<Iso6391>.Parse("no"),
            },
        };

        // Act
        var act = () =>
        {
            var correspondence = baseCorrespondence with { DueDateTime = DateTimeOffset.Now.AddSeconds(-1) };
            correspondence.Validate();
        };

        // Assert
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(act);
        Assert.Matches("^.*not\\ be.*in\\ the\\ past$", ex.Message);
    }

    [Fact]
    public void Validate_ValidatesNoBeforePublishDate()
    {
        // Arrange
        var baseCorrespondence = new CorrespondenceRequest
        {
            ResourceId = "resource-id",
            SendersReference = "senders-reference",
            RequestedPublishTime = DateTimeOffset.Now.AddDays(2),
            Recipients = [OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1))],
            Content = new CorrespondenceContent
            {
                Title = "title",
                Body = "body",
                Summary = "summary",
                Language = LanguageCode<Iso6391>.Parse("no"),
            },
        };

        // Act
        var act = () =>
        {
            var correspondence = baseCorrespondence with { DueDateTime = DateTimeOffset.Now.AddDays(1) };
            correspondence.Validate();
        };

        // Assert
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(act);
        Assert.Contains("not be prior to", ex.Message);
    }

    [Fact]
    public void Validate_RejectsOverrideRegisteredContactInformationWithoutCustomRecipients()
    {
        // Arrange
        CorrespondenceRequest Build(IReadOnlyList<CorrespondenceNotificationRecipient>? customRecipients) =>
            new()
            {
                ResourceId = "resource-id",
                SendersReference = "senders-reference",
                Recipients = [OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(1))],
                Content = new CorrespondenceContent
                {
                    Title = "title",
                    Body = "body",
                    Summary = "summary",
                    Language = LanguageCode<Iso6391>.Parse("no"),
                },
                Notification = new CorrespondenceNotification
                {
                    NotificationTemplate = CorrespondenceNotificationTemplate.GenericAltinnMessage,
                    OverrideRegisteredContactInformation = true,
                    CustomRecipients = customRecipients,
                },
            };

        // Act
        var withNone = () => Build(null).Validate();
        var withEmpty = () => Build([]).Validate();
        var withOne = () =>
            Build([new CorrespondenceNotificationRecipient { EmailAddress = "a@example.com" }]).Validate();

        // Assert
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(withNone);
        Assert.Contains("CustomRecipients", ex.Message);
        var ex2 = Assert.ThrowsAny<CorrespondenceArgumentException>(withEmpty);
        Assert.Contains("CustomRecipients", ex2.Message);
        withOne();
    }

    [Fact]
    public void Validate_RejectsUnusableIdempotentKeys()
    {
        // Arrange
        CorrespondenceRequest Build(Guid? key, int recipientCount) =>
            new()
            {
                ResourceId = "resource-id",
                SendersReference = "senders-reference",
                Recipients = Enumerable
                    .Range(1, recipientCount)
                    .Select(i => OrganizationOrPersonIdentifier.Create(TestHelpers.GetOrganizationNumber(i)))
                    .ToList(),
                Content = new CorrespondenceContent
                {
                    Title = "title",
                    Body = "body",
                    Summary = "summary",
                    Language = LanguageCode<Iso6391>.Parse("no"),
                },
                IdempotentKey = key,
            };

        // Act
        var empty = () => Build(Guid.Empty, 1).Validate();
        var manyRecipients = () => Build(Guid.NewGuid(), 2).Validate();
        var valid = () => Build(Guid.NewGuid(), 1).Validate();
        var noKeyManyRecipients = () => Build(null, 2).Validate();

        // Assert: the API rejects both of these, so they must fail before the request is sent
        var ex = Assert.ThrowsAny<CorrespondenceArgumentException>(empty);
        Assert.Contains("empty GUID", ex.Message);
        var ex2 = Assert.ThrowsAny<CorrespondenceArgumentException>(manyRecipients);
        Assert.Contains("more than one recipient", ex2.Message);
        valid();
        noKeyManyRecipients();
    }
}

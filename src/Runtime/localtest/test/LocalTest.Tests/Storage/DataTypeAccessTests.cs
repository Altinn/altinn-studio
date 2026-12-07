using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using Xunit;

namespace LocalTest.Tests.Storage;

public sealed class DataTypeAccessTests
{
    private const string RequiredAction = "read-sensitive";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOrWrite_CalledByTheAppThatOwnsTheInstance_AllowsWithoutCheckingTheAction(bool write)
    {
        var authorization = new Mock<IAuthorization>(MockBehavior.Strict);
        authorization.Setup(service => service.IsCalledByApp(It.IsAny<Instance>())).Returns(true);

        Assert.True(await CanReadOrWrite(authorization.Object, write));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOrWrite_CalledBySomeoneElse_ChecksTheAction(bool write)
    {
        var authorization = new Mock<IAuthorization>(MockBehavior.Strict);
        authorization.Setup(service => service.IsCalledByApp(It.IsAny<Instance>())).Returns(false);
        authorization
            .Setup(service =>
                service.AuthorizeInstanceAction(
                    It.IsAny<Instance>(),
                    RequiredAction,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false);

        Assert.False(await CanReadOrWrite(authorization.Object, write));
    }

    private static Task<bool> CanReadOrWrite(IAuthorization authorization, bool write)
    {
        var dataType = new DataType
        {
            Id = "sensitive",
            ActionRequiredToRead = RequiredAction,
            ActionRequiredToWrite = RequiredAction,
        };
        var instance = new Instance { Org = "ttd", AppId = "ttd/app" };
        return write
            ? dataType.CanWrite(authorization, instance, CancellationToken.None)
            : dataType.CanRead(authorization, instance, CancellationToken.None);
    }
}

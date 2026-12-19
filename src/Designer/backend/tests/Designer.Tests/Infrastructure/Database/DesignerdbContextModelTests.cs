using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Designer.Repository.ORMImplementation.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Designer.Tests.Infrastructure.Database;

public class DesignerdbContextModelTests
{
    // From EF Core 11 Property() maps a list as a scalar, which the migrations do not, so a list needs
    // PrimitiveCollection(). Reading the model opens no connection.
    [Fact]
    public void Model_MapsEveryListAsAPrimitiveCollection()
    {
        using var context = new DesignerdbContext(
            new DbContextOptionsBuilder<DesignerdbContext>().UseNpgsql("Host=localhost").Options
        );

        IProperty[] lists =
        [
            .. context
                .Model.GetEntityTypes()
                .SelectMany(entityType => entityType.GetProperties())
                .Where(property => IsList(property.ClrType)),
        ];

        Assert.NotEmpty(lists);
        Assert.All(
            lists,
            property =>
                Assert.True(
                    property.IsPrimitiveCollection,
                    $"{property.DeclaringType.DisplayName()}.{property.Name} is mapped as a scalar."
                )
        );
    }

    private static bool IsList(Type type) =>
        type != typeof(string)
        && type != typeof(byte[])
        && type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
}

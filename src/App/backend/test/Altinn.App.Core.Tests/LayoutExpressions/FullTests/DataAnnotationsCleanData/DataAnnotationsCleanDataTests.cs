using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Core.Tests.Features.Validators.Default;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;
using DataType = Altinn.Platform.Storage.Interface.Models.DataType;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.DataAnnotationsCleanData;

/// <summary>
/// Verifies that <see cref="DataAnnotationValidator"/> and <see cref="XsdValidator"/> validate the cleaned data model
/// (data from hidden components removed) when <c>AppSettings.RemoveHiddenData</c> or <c>AppSettings.ValidateWithoutHiddenData</c>
/// is enabled, and the full data model otherwise.
/// </summary>
public class DataAnnotationsCleanDataTests(ITestOutputHelper outputHelper, DataAnnotationsTestFixture fixture)
    : IClassFixture<DataAnnotationsTestFixture>
{
    public class Model
    {
        [JsonPropertyName("HideFields")]
        public bool HideFields { get; set; }

        [Range(0, 100)]
        [JsonPropertyName("VisibleRange")]
        public decimal? VisibleRange { get; set; }

        [Range(0, 100)]
        [JsonPropertyName("HiddenRange")]
        public decimal? HiddenRange { get; set; }

        /// <summary>
        /// Bound to a hidden component with <c>removeWhenHidden: false</c>
        /// </summary>
        [Range(0, 100)]
        [JsonPropertyName("HiddenRangeKeep")]
        public decimal? HiddenRangeKeep { get; set; }

        [Required]
        [JsonPropertyName("HiddenRequired")]
        public string? HiddenRequired { get; set; }

        /// <summary>
        /// Non-nullable value types are reset to <c>default</c> (0) when removed, not null
        /// </summary>
        [Range(1, 100)]
        [JsonPropertyName("HiddenNonNullableRange")]
        public int HiddenNonNullableRange { get; set; }

        [JsonPropertyName("Group")]
        public List<Row?>? Group { get; set; }

        public class Row
        {
            [JsonPropertyName("altinnRowId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public Guid AltinnRowId { get; set; }

            [JsonPropertyName("HideRow")]
            public bool HideRow { get; set; }

            [Range(0, 100)]
            [JsonPropertyName("RowRange")]
            public decimal? RowRange { get; set; }
        }
    }

    private const string DataTypeId = "mainLayout_dataType";

    /// <summary>
    /// All annotated fields hold invalid values. The hidden ones are only bound to components hidden by
    /// <see cref="Model.HideFields"/>, and the first group row is hidden by <c>hiddenRow</c>.
    /// </summary>
    private static Model CreateInvalidModel() =>
        new()
        {
            HideFields = true,
            VisibleRange = 999,
            HiddenRange = 999,
            HiddenRangeKeep = 999,
            HiddenRequired = "present while hidden",
            HiddenNonNullableRange = 999,
            Group = [new() { HideRow = true, RowRange = 999 }, new() { HideRow = false, RowRange = 999 }],
        };

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Validate_RespectsRemoveHiddenData(bool removeHiddenData, bool validateWithoutHiddenData)
    {
        var validatesCleanData = removeHiddenData || validateWithoutHiddenData;
        var data = CreateInvalidModel();
        var accessorFixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(Model), MaxCount: 1)],
            outputHelper
        );
        accessorFixture.AddFormData(data);
        accessorFixture.AppSettings.RemoveHiddenData = removeHiddenData;
        accessorFixture.AppSettings.ValidateWithoutHiddenData = validateWithoutHiddenData;
        accessorFixture
            .DataElementAccessCheckerMock.Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);

        var httpContextAccessor = new Mock<IHttpContextAccessor>();
        httpContextAccessor.SetupGet(a => a.HttpContext).Returns(new DefaultHttpContext());
        accessorFixture.ServiceCollection.AddSingleton(httpContextAccessor.Object);
        accessorFixture.ServiceCollection.AddSingleton(
            fixture.App.Services.GetRequiredService<IObjectModelValidator>()
        );
        accessorFixture.ServiceCollection.AddTransient<IFormDataValidator, DataAnnotationValidator>();

        await using var sp = accessorFixture.BuildServiceProvider();
        var dataUnitOfWorkInitializer = sp.GetRequiredService<InstanceDataUnitOfWorkInitializer>();
        var dataMutator = await dataUnitOfWorkInitializer.Init(
            accessorFixture.Instance,
            StorageVersionMetadata.Empty,
            DataAccessorFixture.TaskId,
            "nb"
        );
        var validationService = sp.GetRequiredService<IValidationService>();

        var dataType = dataMutator.GetDataType(DataTypeId);
        var changes = new DataElementChanges([
            new FormDataChange(
                contentType: "application/xml",
                dataType: dataType,
                dataElement: null,
                currentBinaryData: null,
                previousBinaryData: null,
                currentFormDataWrapper: FormDataWrapperFactory.Create(data, dataType, null),
                previousFormDataWrapper: FormDataWrapperFactory.Create(new Model(), dataType, null),
                type: ChangeType.Created
            ),
        ]);
        var incrementalIssues = await validationService.ValidateIncrementalFormData(
            dataMutator,
            DataAccessorFixture.TaskId,
            changes,
            []
        );
        var fullIssues = await validationService.ValidateInstanceAtTask(
            dataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var incrementalFields = incrementalIssues
            .Single(p => p.Source == ValidationIssueSources.DataAnnotations)
            .Issues.Select(i => i.Field)
            .ToList();
        var fullFields = fullIssues
            .Where(i => i.Source == ValidationIssueSources.DataAnnotations)
            .Select(i => i.Field)
            .ToList();

        foreach (var fields in new[] { incrementalFields, fullFields })
        {
            // Visible fields are validated regardless of the setting, and so is data that is kept while hidden
            Assert.Contains("VisibleRange", fields);
            Assert.Contains("Group[1].RowRange", fields);
            Assert.Contains("HiddenRangeKeep", fields);

            if (validatesCleanData)
            {
                // Hidden fields are removed before validation, so their invalid values are not reported
                Assert.DoesNotContain("HiddenRange", fields);
                Assert.DoesNotContain("Group[0].RowRange", fields);
            }
            else
            {
                Assert.Contains("HiddenRange", fields);
                Assert.Contains("Group[0].RowRange", fields);
            }
        }

        // The snapshot documents the remaining behaviour, which is a consequence of how the clean accessor works:
        // * HiddenRangeKeep is validated while hidden, since removeWhenHidden: false keeps it in the stored data.
        // * HiddenRequired only fails when hidden data is removed, because the removed value is null.
        // * HiddenNonNullableRange fails in both modes, because a removed int is reset to 0, not null.
        await Verify(new { IncrementalIssues = incrementalIssues, FullIssues = fullIssues })
            .UseParameters(removeHiddenData, validateWithoutHiddenData);
    }

    /// <summary>
    /// Lax schema that only declares the range-restricted fields, so that other elements are not validated.
    /// </summary>
    private const string RangeSchema = """
        <?xml version="1.0" encoding="utf-8"?>
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" elementFormDefault="qualified">
          <xs:simpleType name="Decimal0To100">
            <xs:restriction base="xs:decimal">
              <xs:minInclusive value="0"/>
              <xs:maxInclusive value="100"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:simpleType name="Int1To100">
            <xs:restriction base="xs:int">
              <xs:minInclusive value="1"/>
              <xs:maxInclusive value="100"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:complexType name="Lax">
            <xs:sequence>
              <xs:any processContents="lax" minOccurs="0" maxOccurs="unbounded"/>
            </xs:sequence>
          </xs:complexType>
          <xs:element name="Model" type="Lax"/>
          <xs:element name="VisibleRange" type="Decimal0To100" nillable="true"/>
          <xs:element name="HiddenRange" type="Decimal0To100" nillable="true"/>
          <xs:element name="HiddenRangeKeep" type="Decimal0To100" nillable="true"/>
          <xs:element name="HiddenNonNullableRange" type="Int1To100"/>
          <xs:element name="RowRange" type="Decimal0To100" nillable="true"/>
        </xs:schema>
        """;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task XsdValidator_RespectsRemoveHiddenData(bool removeHiddenData, bool validateWithoutHiddenData)
    {
        var validatesCleanData = removeHiddenData || validateWithoutHiddenData;
        var data = CreateInvalidModel();
        var accessorFixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(Model), MaxCount: 1)],
            outputHelper
        );
        accessorFixture.AddFormData(data);
        accessorFixture.AppSettings.RemoveHiddenData = removeHiddenData;
        accessorFixture.AppSettings.ValidateWithoutHiddenData = validateWithoutHiddenData;
        accessorFixture
            .DataElementAccessCheckerMock.Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);
        accessorFixture.AppResourcesMock.Setup(a => a.GetXsdSchema(DataTypeId)).Returns(RangeSchema);
        accessorFixture.ServiceCollection.AddTransient<IValidator, XsdValidator>();

        await using var sp = accessorFixture.BuildServiceProvider();
        var dataUnitOfWorkInitializer = sp.GetRequiredService<InstanceDataUnitOfWorkInitializer>();
        var dataMutator = await dataUnitOfWorkInitializer.Init(
            accessorFixture.Instance,
            StorageVersionMetadata.Empty,
            DataAccessorFixture.TaskId,
            "nb"
        );
        var validationService = sp.GetRequiredService<IValidationService>();

        var issues = await validationService.ValidateInstanceAtTask(dataMutator, DataAccessorFixture.TaskId, [], null);
        foreach (var issue in issues)
        {
            outputHelper.WriteLine($"{issue.Source}: {issue.Description}");
        }
        var paths = issues.Where(i => i.Source == "Xsd").Select(i => i.CustomTextParameters?["path"]).ToList();

        if (validatesCleanData)
        {
            // Only the visible fields, the field kept with removeWhenHidden: false and the visible row are left. The
            // path is in the XML of the cleaned data and is not mapped back to the original rows, so the visible row
            // is the only row here. The hidden int is reset to 0, not removed, so it fails the restriction to 1-100.
            Assert.Equal(
                [
                    "/Model/VisibleRange",
                    "/Model/HiddenRangeKeep",
                    "/Model/HiddenNonNullableRange",
                    "/Model/Group/Row/RowRange",
                ],
                paths
            );
        }
        else
        {
            Assert.Equal(
                [
                    "/Model/VisibleRange",
                    "/Model/HiddenRange",
                    "/Model/HiddenRangeKeep",
                    "/Model/HiddenNonNullableRange",
                    "/Model/Group/Row[1]/RowRange",
                    "/Model/Group/Row[2]/RowRange",
                ],
                paths
            );
        }
    }
}

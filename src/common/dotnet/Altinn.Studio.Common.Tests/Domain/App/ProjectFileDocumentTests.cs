using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class ProjectFileDocumentTests
{
    private static ProjectFileDocument Document(string text)
    {
        Assert.True(ProjectFileDocument.TryParse(TextContent.From(text).Encode(), out var document, out var error));
        Assert.Null(error);
        return document;
    }

    private static string Write(string text, Action<ProjectFileWriter> write)
    {
        var edit = Document(text).Edit();
        write(new ProjectFileWriter(edit));
        return edit.ToContent().Value;
    }

    private static string Property(string text) => Assert.Single(ProjectFile.Read(Document(text)).Properties).Value;

    [Fact]
    public void ReplacesAPackageAndItsVersionWithoutLosingMetadata()
    {
        const string xml =
            """<Project><ItemGroup><PackageReference include="Old" PrivateAssets="all"><Version>1</Version></PackageReference></ItemGroup></Project>""";
        Assert.Equal(
            xml.Replace("Old", "New").Replace(">1<", ">2<"),
            Write(xml, writer => writer.SetPackageReferenceVersion("old", "2", "New"))
        );
    }

    [Fact]
    public void ReplacesOnlyMatchingPropertyValues()
    {
        const string text =
            "<Project><PropertyGroup><Name>A</Name><name>B</name><Other>A</Other></PropertyGroup></Project>";
        Assert.Equal(
            "<Project><PropertyGroup><Name>C</Name><name>B</name><Other>A</Other></PropertyGroup></Project>",
            Write(text, writer => writer.ReplacePropertyValue("name", "A", "C"))
        );
    }

    [Fact]
    public void ReadsTopLevelGroupsInDeclarationOrderAndSkipsChoose()
    {
        var document = Document(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <Using Include="Altinn.App.Core.Features" />
                <ProjectReference Include="../Lib/Lib.csproj" />
                <PackageVersion Include="Altinn.App.Core" Version="8.0.0" />
              </ItemGroup>
              <Choose>
                <When Condition="true">
                  <PropertyGroup>
                    <Ignored>x</Ignored>
                  </PropertyGroup>
                </When>
              </Choose>
            </Project>
            """
        );

        Assert.Empty(document.Problems);
        var file = ProjectFile.Read(document);
        Assert.Equal(["TargetFramework", "ImplicitUsings"], file.Properties.Select(property => property.Name));
        Assert.Equal("Altinn.App.Api", Assert.Single(file.References.Packages).Name);
        Assert.Equal("Altinn.App.Core.Features", Assert.Single(file.Usings).Name);
        Assert.Equal("../Lib/Lib.csproj", Assert.Single(file.References.Projects).Name);
        Assert.Equal("Altinn.App.Core", Assert.Single(file.PackageVersions).Name);
    }

    [Fact]
    public void AFileThatIsNotXmlInUtf8HasNoDocument()
    {
        Assert.False(
            ProjectFileDocument.TryParse(TextContent.From("<Project>").Encode(), out var document, out var error)
        );
        Assert.Null(document);
        Assert.IsType<AppFileError.NotXml>(error);

        Assert.False(ProjectFileDocument.TryParse([0x3C, 0xFF, 0x3E], out _, out error));
        Assert.IsType<AppFileError.NotUtf8>(error);
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><A> x </A></PropertyGroup></Project>", "x")]
    [InlineData("<Project><PropertyGroup><A>x<!--c-->y</A></PropertyGroup></Project>", "xy")]
    [InlineData("<Project><PropertyGroup><A>x<!--c-->  <!--d-->y</A></PropertyGroup></Project>", "x  y")]
    [InlineData("<Project><PropertyGroup><A>x<?pi a?>  <?pi b?>y</A></PropertyGroup></Project>", "x  y")]
    [InlineData("<Project><PropertyGroup><A>a<B>c</B>  <B/>b</A></PropertyGroup></Project>", "a  b")]
    [InlineData("<Project><PropertyGroup><A> <![CDATA[ a ]]> b </A></PropertyGroup></Project>", "a  b")]
    [InlineData("<Project><PropertyGroup><A>&amp;&#65;</A></PropertyGroup></Project>", "&A")]
    [InlineData("<Project><PropertyGroup><A/></PropertyGroup></Project>", "")]
    [InlineData(
        "<!DOCTYPE Project [<!ENTITY e \"v\">]><Project><PropertyGroup><A>x</A></PropertyGroup></Project>",
        "x"
    )]
    public void APropertyIsTheTextItHoldsAsMsbuildReadsIt(string text, string value) =>
        Assert.Equal(value, Property(text));

    [Fact]
    public void AnEntityThatADocumentTypeDeclaresIsNotKnownAndSoNotXml()
    {
        const string text =
            "<!DOCTYPE Project [<!ENTITY e \"v\">]><Project><PropertyGroup><A>&e;</A></PropertyGroup></Project>";

        Assert.False(ProjectFileDocument.TryParse(TextContent.From(text).Encode(), out _, out var error));
        Assert.IsType<AppFileError.NotXml>(error);
    }

    [Fact]
    public void NamesAreReadInAnyCaseAndNamespaceAndAConditionOnAGroupAppliesToWhatIsInIt()
    {
        var file = ProjectFile.Read(
            Document(
                """
                <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
                  <propertygroup Condition="'$(Configuration)' == 'Debug'">
                    <DefineConstants>DEBUG</DefineConstants>
                  </propertygroup>
                  <ITEMGROUP>
                    <packagereference include=" Altinn.App.Core " version="8.0.0">
                      <VERSION Condition="true"> 8.1.0 </VERSION>
                      <Other><Version>9.0.0</Version></Other>
                    </packagereference>
                  </ITEMGROUP>
                  <ImportGroup />
                </Project>
                """
            )
        );

        Assert.Equal(new ProjectFile.Property("DefineConstants", "DEBUG", true), Assert.Single(file.Properties));
        Assert.Equal(
            new ProjectReferenceItems.Item(
                ProjectReferenceItems.Operation.Include,
                "Altinn.App.Core",
                "8.1.0",
                null,
                Conditional: true,
                VersionAttribute: false
            ),
            Assert.Single(file.References.Packages)
        );
        Assert.True(file.ImportsFiles);
    }

    [Fact]
    public void AnItemIsReadAsMsbuildReadsItsAttributesAndMetadata()
    {
        var file = ProjectFile.Read(
            Document(
                """
                <Project>
                  <ItemGroup>
                    <PackageReference Include="A" Update="B" Version="1"><Version>2</Version></PackageReference>
                    <PackageReference Remove="C" />
                    <PackageReference Include="" />
                    <PackageVersion Include="D" Version="1" VersionOverride="2" />
                  </ItemGroup>
                </Project>
                """
            )
        );

        Assert.Equal(
            [
                new ProjectReferenceItems.Item(ProjectReferenceItems.Operation.Update, "B", "2", null, false, false),
                new ProjectReferenceItems.Item(ProjectReferenceItems.Operation.Remove, "C", null, null, false, false),
            ],
            file.References.Packages
        );
        Assert.Equal(
            new ProjectReferenceItems.Item(ProjectReferenceItems.Operation.Include, "D", "1", "2", false, true),
            Assert.Single(file.PackageVersions)
        );
        Assert.False(file.ImportsFiles);
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>", "Microsoft.NET.Sdk.Web")]
    [InlineData("<Project sdk=\" Microsoft.NET.Sdk/1.0 \"></Project>", "Microsoft.NET.Sdk/1.0")]
    [InlineData("<Project></Project>", null)]
    public void TheSdkIsWhatTheProjectElementNames(string text, string? sdk) =>
        Assert.Equal(sdk, ProjectFile.Read(Document(text)).Sdk);

    [Fact]
    public void AUsingItemGivesAGlobalUsingForEachNameItLists()
    {
        var file = ProjectFile.Read(
            Document(
                """
                <Project>
                  <ItemGroup>
                    <Using Include="System.Text.Json; Altinn.App.Core.Features" />
                    <Using Include="Features" Alias="F" />
                    <Using Include="Math" Static="True" Condition="true" />
                    <Using Include="Empty" Alias=" " />
                    <Using Include="Metadata"><Static>true</Static></Using>
                    <Using Remove="System.IO" />
                  </ItemGroup>
                </Project>
                """
            )
        );

        Assert.Equal(
            [
                new ProjectFile.GlobalUsing(
                    ProjectReferenceItems.Operation.Include,
                    "System.Text.Json",
                    false,
                    false,
                    false
                ),
                new ProjectFile.GlobalUsing(
                    ProjectReferenceItems.Operation.Include,
                    "Altinn.App.Core.Features",
                    false,
                    false,
                    false
                ),
                new ProjectFile.GlobalUsing(ProjectReferenceItems.Operation.Include, "Features", true, false, false),
                new ProjectFile.GlobalUsing(ProjectReferenceItems.Operation.Include, "Math", false, true, true),
                new ProjectFile.GlobalUsing(ProjectReferenceItems.Operation.Include, "Empty", false, false, false),
                new ProjectFile.GlobalUsing(ProjectReferenceItems.Operation.Include, "Metadata", false, true, false),
                new ProjectFile.GlobalUsing(ProjectReferenceItems.Operation.Remove, "System.IO", false, false, false),
            ],
            file.Usings
        );
    }

    [Fact]
    public void ReadsBytesWithAByteOrderMark()
    {
        const string text = "<Project><PropertyGroup><A>x</A></PropertyGroup></Project>";
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];

        Assert.True(ProjectFile.TryParse((ReadOnlyMemory<byte>)bytes, out var fromBytes));
        Assert.Equal("x", Assert.Single(fromBytes.Properties).Value);
    }

    [Theory]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Swashbuckle.AspNetCore\" Version=\"6.5.0\" />\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup Condition=\"true\">\n    <PackageReference Include=\" swashbuckle.aspnetcore \" />\n  </ItemGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Swashbuckle.AspNetCore\">\n      <Version>6.5.0</Version>\n    </PackageReference>\n  </ItemGroup>\n</Project>",
        "<Project>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <!-- API documentation -->\n    <PackageReference Include=\"Swashbuckle.AspNetCore\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <!-- API documentation -->\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project><ItemGroup><PackageReference Include=\"Swashbuckle.AspNetCore\" /></ItemGroup><ItemGroup><PackageReference Update=\"Swashbuckle.AspNetCore\" /></ItemGroup></Project>",
        "<Project><ItemGroup><PackageReference Update=\"Swashbuckle.AspNetCore\" /></ItemGroup></Project>"
    )]
    public void APackageReferenceIsRemovedWithAnItemGroupItLeavesEmpty(string text, string expected) =>
        Assert.Equal(
            expected,
            Write(text, writer => Assert.True(writer.RemovePackageReference("Swashbuckle.AspNetCore")))
        );

    [Theory]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <None Update=\"a.cer\">\n      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>\n    </None>\n    <None Update=\"b.cer\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <None Update=\"b.cer\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <None Update=\".\\A.CER\" />\n  </ItemGroup>\n  <ItemGroup>\n    <Content Include=\" ./a.cer \" />\n  </ItemGroup>\n</Project>",
        "<Project>\n</Project>"
    )]
    public void AFileItemIsRemovedWithAnItemGroupItLeavesEmpty(string text, string expected) =>
        Assert.Equal(expected, Write(text, writer => Assert.True(writer.RemoveFileItems("a.cer"))));

    [Fact]
    public void APatternIsRemovedWithEitherSeparatorButNotExpanded()
    {
        const string text =
            "<Project><ItemGroup><None Update=\"**\\RuleHandler.js\" /><None Update=\"**/RuleHandler.js\" /><None Update=\"ui/RuleHandler.js\" /></ItemGroup></Project>";

        Assert.Equal(
            "<Project><ItemGroup><None Update=\"ui/RuleHandler.js\" /></ItemGroup></Project>",
            Write(text, writer => Assert.True(writer.RemoveFileItems("**/RuleHandler.js")))
        );
    }

    [Fact]
    public void FileItemsForOtherFilesStay()
    {
        const string text =
            "<Project><ItemGroup><None Update=\"x/a.cer\" /><None Include=\"a.cer;b.cer\" /><None Remove=\"a.cer\" /><PackageReference Include=\"a.cer\" /></ItemGroup></Project>";

        Assert.Equal(text, Write(text, writer => Assert.False(writer.RemoveFileItems("a.cer"))));
    }

    [Fact]
    public void RemovingAPackageTheFileDoesNotReferenceChangesNothing()
    {
        const string text = "<Project><ItemGroup><PackageReference Include=\"A\" /></ItemGroup></Project>";

        Assert.Equal(text, Write(text, writer => Assert.False(writer.RemovePackageReference("B"))));
    }

    [Theory]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" />\n    <PackageReference Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />\n    <PackageReference Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\" altinn.app.api \" version='8.0.0'>\n      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>\n    </PackageReference>\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\" altinn.app.api \" version='9.0.0'>\n      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>\n    </PackageReference>\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\">\n      <Version>8.0.0</Version>\n    </PackageReference>\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\">\n      <Version>9.0.0</Version>\n    </PackageReference>\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />\n  </ItemGroup>\n</Project>"
    )]
    public void APackageReferenceVersionIsSetWhereTheFileWritesIt(string text, string expected) =>
        Assert.Equal(
            expected,
            Write(text, writer => Assert.True(writer.SetPackageReferenceVersion("Altinn.App.Api", "9.0.0")))
        );

    [Fact]
    public void SettingTheVersionOfAPackageThatIsNotIncludedChangesNothing()
    {
        const string text =
            "<Project><ItemGroup><PackageReference Include=\"A\" Version=\"1.0.0\" /><PackageReference Update=\"B\" Version=\"1.0.0\" /></ItemGroup></Project>";

        Assert.Equal(text, Write(text, writer => Assert.False(writer.SetPackageReferenceVersion("B", "2.0.0"))));
    }

    [Fact]
    public void ReplacingAPackageKeepsWhatElseEachReferenceSays()
    {
        const string text =
            "<Project><ItemGroup><PackageReference include=\"a\" Version=\"1.0.0\" PrivateAssets=\"all\" /><PackageReference Include=\"A\" Condition=\"true\"><Version>1.0.0</Version></PackageReference><PackageReference Include=\"C\" Version=\"1.0.0\" /></ItemGroup></Project>";

        Assert.Equal(
            "<Project><ItemGroup><PackageReference include=\"B\" Version=\"2.0.0\" PrivateAssets=\"all\" /><PackageReference Include=\"B\" Condition=\"true\"><Version>2.0.0</Version></PackageReference><PackageReference Include=\"C\" Version=\"1.0.0\" /></ItemGroup></Project>",
            Write(text, writer => Assert.True(writer.SetPackageReferenceVersion("A", "2.0.0", "B")))
        );
        Assert.Equal(text, Write(text, writer => Assert.False(writer.SetPackageReferenceVersion("D", "2.0.0", "B"))));
    }

    [Fact]
    public void SettingTheVersionOfARemovedPackageChangesNothing()
    {
        const string text =
            "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"A\" Version=\"1.0.0\" />\n    <PackageReference Include=\"B\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>";

        Assert.Equal(
            "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"B\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>",
            Write(
                text,
                writer =>
                {
                    Assert.True(writer.RemovePackageReference("A"));
                    Assert.False(writer.SetPackageReferenceVersion("A", "2.0.0"));
                }
            )
        );
    }

    [Fact]
    public void PackagesRemovedOneAtATimeFromOneGroupTakeTheGroupWithTheLast()
    {
        const string text =
            "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"A\" />\n    <PackageReference Include=\"B\" />\n  </ItemGroup>\n</Project>";

        Assert.Equal(
            "<Project>\n</Project>",
            Write(
                text,
                writer =>
                {
                    writer.RemovePackageReference("A");
                    writer.RemovePackageReference("B");
                }
            )
        );
    }

    [Theory]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <ImplicitUsings>disable</ImplicitUsings>\n  </PropertyGroup>\n  <PropertyGroup Condition=\"true\">\n    <implicitusings>enable</implicitusings>\n    <ImplicitUsings>false</ImplicitUsings>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n  <PropertyGroup Condition=\"true\">\n    <implicitusings>enable</implicitusings>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup Condition=\"true\">\n    <A>1</A>\n  </PropertyGroup>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup Condition=\"true\">\n    <A>1</A>\n  </PropertyGroup>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <None Include=\"a\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n  <ItemGroup>\n    <None Include=\"a\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"></Project>",
        "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"
    )]
    public void APropertyIsSetWhereverTheFileSetsItOrAddedToTheFirstGroupWithoutACondition(
        string text,
        string expected
    ) => Assert.Equal(expected, Write(text, writer => writer.SetProperty("ImplicitUsings", "enable")));

    [Theory]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n  <ItemGroup Condition=\"true\">\n    <Using Include=\"X\" />\n  </ItemGroup>\n  <ItemGroup>\n    <Using Include=\"Y\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n  <ItemGroup Condition=\"true\">\n    <Using Include=\"X\" />\n  </ItemGroup>\n  <ItemGroup>\n    <Using Include=\"Y\" />\n    <Using Include=\"Altinn.App.Core.Features\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n  <PropertyGroup>\n    <B>1</B>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n  <ItemGroup>\n    <Using Include=\"Altinn.App.Core.Features\" />\n  </ItemGroup>\n  <PropertyGroup>\n    <B>1</B>\n  </PropertyGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <Target Name=\"T\" />\n</Project>",
        "<Project>\n  <ItemGroup>\n    <Using Include=\"Altinn.App.Core.Features\" />\n  </ItemGroup>\n  <Target Name=\"T\" />\n</Project>"
    )]
    public void AGlobalUsingJoinsTheOthersOrFollowsTheFirstPropertyGroup(string text, string expected) =>
        Assert.Equal(expected, Write(text, writer => writer.AddGlobalUsing("Altinn.App.Core.Features")));

    [Fact]
    public void APropertyAndAGlobalUsingAddedToAFileWithoutGroupsComeInTheOrderAskedFor()
    {
        Assert.Equal(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n  <ItemGroup>\n    <Using Include=\"Altinn.App.Core.Features\" />\n  </ItemGroup>\n</Project>",
            Write(
                "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>",
                writer =>
                {
                    writer.SetProperty("ImplicitUsings", "enable");
                    writer.AddGlobalUsing("Altinn.App.Core.Features");
                }
            )
        );
    }

    [Theory]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup Condition=\"true\">\n    <A>1</A>\n  </PropertyGroup>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup Condition=\"true\">\n    <A>1</A>\n  </PropertyGroup>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <ItemGroup>\n    <None Include=\"a\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n  <ItemGroup>\n    <None Include=\"a\" />\n  </ItemGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591</NoWarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <nowarn>$(NoWarn);1998;8981</nowarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <nowarn>$(NoWarn);1998;8981;1591</nowarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <NoWarn>CS8981</NoWarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>CS8981;1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <NoWarn />\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        false
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup Condition=\"'$(Configuration)' == 'Release'\">\n    <NoWarn>$(NoWarn);1591</NoWarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup Condition=\"'$(Configuration)' == 'Release'\">\n    <NoWarn>$(NoWarn);1591;1998</NoWarn>\n  </PropertyGroup>\n</Project>",
        true
    )]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591</NoWarn>\n  </PropertyGroup>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);IDE0290</NoWarn>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);1591</NoWarn>\n  </PropertyGroup>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);IDE0290</NoWarn>\n  </PropertyGroup>\n</Project>",
        false
    )]
    public void IgnoredWarningsAreAddedOrAppendedWhenThereIsAtMostOneNoWarn(
        string text,
        string expected,
        bool changed
    ) => Assert.Equal(expected, Write(text, writer => Assert.Equal(changed, writer.IgnoreWarnings("1591", "1998"))));

    [Fact]
    public void IgnoringNoWarningsChangesNothing()
    {
        const string text =
            "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>";

        Assert.Equal(text, Write(text, writer => Assert.False(writer.IgnoreWarnings())));
    }

    [Theory]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup Condition=\"true\">\n    <ProjectReference Include=\"../Other/Other.csproj\" />\n  </ItemGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../Lib/Lib.csproj\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup Condition=\"true\">\n    <ProjectReference Include=\"../Other/Other.csproj\" />\n  </ItemGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../Lib/Lib.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project>\n  <ItemGroup Condition=\"true\">\n    <ProjectReference Include=\"../Other/Other.csproj\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <ItemGroup Condition=\"true\">\n    <ProjectReference Include=\"../Other/Other.csproj\" />\n  </ItemGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\" />",
        "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n  <ItemGroup>\n    <ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>"
    )]
    public void ProjectReferencesJoinAnUnconditionalGroupOrAppendOneGroupAtTheEnd(string text, string expected) =>
        Assert.Equal(
            expected,
            Write(
                text,
                writer =>
                    Assert.True(
                        writer.AddProjectReferences(
                            "../src/Altinn.App.Core/Altinn.App.Core.csproj",
                            "../src/Altinn.App.Api/Altinn.App.Api.csproj"
                        )
                    )
            )
        );

    [Fact]
    public void AddingProjectReferencesSkipsDuplicatesAndChangesNothingWhenAlreadyPresent()
    {
        const string text =
            "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"..\\src\\Altinn.App.Api\\Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>";

        Assert.Equal(
            text,
            Write(
                text,
                writer => Assert.False(writer.AddProjectReferences("../src/altinn.app.api/altinn.app.api.csproj"))
            )
        );
        Assert.Equal(text, Write(text, writer => Assert.False(writer.AddProjectReferences())));

        Assert.Equal(
            "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"..\\src\\Altinn.App.Api\\Altinn.App.Api.csproj\" />\n    <ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />\n  </ItemGroup>\n</Project>",
            Write(
                text,
                writer =>
                {
                    Assert.True(
                        writer.AddProjectReferences(
                            "../src/Altinn.App.Api/Altinn.App.Api.csproj",
                            "../src/Altinn.App.Core/Altinn.App.Core.csproj",
                            "../src/Altinn.App.Core/Altinn.App.Core.csproj"
                        )
                    );
                    Assert.False(writer.AddProjectReferences("../src/Altinn.App.Core/Altinn.App.Core.csproj"));
                }
            )
        );
    }

    [Theory]
    [InlineData(
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" />\n  </ItemGroup>\n</Project>",
        "<Project>\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" />\n  </ItemGroup>\n</Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>",
        "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" /></ItemGroup></Project>"
    )]
    public void ReplacingTheLastPackageReferenceWithAProjectReferenceLeavesOneCleanGroup(
        string text,
        string expected
    ) =>
        Assert.Equal(
            expected,
            Write(
                text,
                writer =>
                {
                    Assert.True(writer.RemovePackageReference("Altinn.App.Api"));
                    Assert.True(writer.AddProjectReferences("../src/Altinn.App.Api/Altinn.App.Api.csproj"));
                    writer.SetProperty("TargetFramework", "net11.0");
                }
            )
        );

    [Fact]
    public void WhatIsWrittenReadsBackAsWritten()
    {
        var edit = Document(
                "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"A\" />\n  </ItemGroup>\n</Project>"
            )
            .Edit();
        var writer = new ProjectFileWriter(edit);
        writer.RemovePackageReference("A");
        writer.SetProperty("ImplicitUsings", "enable");
        writer.AddGlobalUsing("N");
        writer.AddProjectReferences("../Lib/Lib.csproj");

        Assert.True(ProjectFileDocument.TryParse(edit.ToContent().Encode(), out var document, out _));
        var file = ProjectFile.Read(document);
        Assert.Equal(new ProjectFile.Property("ImplicitUsings", "enable", false), Assert.Single(file.Properties));
        Assert.Equal("N", Assert.Single(file.Usings).Name);
        Assert.Empty(file.References.Packages);
        Assert.Equal("../Lib/Lib.csproj", Assert.Single(file.References.Projects).Name);
    }

    [Fact]
    public void AWriterWritesOnlyIntoAProjectFile()
    {
        Assert.True(FormsTextResourcesDocument.TryParse(TextContent.From("{}").Encode(), out var other, out _));

        Assert.Throws<ArgumentException>(() => new ProjectFileWriter(other.Edit()));
    }
}

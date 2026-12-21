using Altinn.App.Api.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.Basic;

[Trait("Category", "Integration")]
[Collection(IntegrationTestCollections.Pdf)]
public class BasicAppTests(ITestOutputHelper _output, AppFixtureClassFixture _classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    public enum TestCase
    {
        SimplifiedNoPrefill,
        SimplifiedWithPrefill,
        MultipartNoPrefill,
        MultipartJsonPrefill, // Should error, allowedContentType does not allow application/json
        MultipartXmlPrefill,
    }

    public enum Auth
    {
        OldUser,
        OldServiceOwner,
        User,
        ServiceOwner,
        SystemUser,
        SelfIdentifiedUser,
    }

    private static bool HasPrefill(TestCase testCase) =>
        testCase is TestCase.SimplifiedWithPrefill or TestCase.MultipartJsonPrefill or TestCase.MultipartXmlPrefill;

    public static TheoryData<TestCase, Auth> FullCases()
    {
        var cases = new TheoryData<TestCase, Auth>();
        foreach (var testCase in Enum.GetValues<TestCase>())
        {
            foreach (var auth in (Auth[])[Auth.OldUser, Auth.User, Auth.OldServiceOwner, Auth.ServiceOwner])
            {
                cases.Add(testCase, auth);
            }
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(FullCases))]
    public async Task Full(TestCase testCase, Auth auth)
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;
        var verifier = fixture.ScopedVerifier;
        verifier.UseTestCase(new { testCase, auth });

        var token = auth switch
        {
            Auth.OldUser => await fixture.Auth.GetOldUserToken(userId: 1337),
            Auth.OldServiceOwner => await fixture.Auth.GetOldServiceOwnerToken(),
            Auth.User => await fixture.Auth.GetUserToken(userId: 1337),
            Auth.ServiceOwner => await fixture.Auth.GetServiceOwnerToken(),
            _ => throw new ArgumentOutOfRangeException(nameof(auth)),
        };

        // Create instance based on testcase
        using var instantiationResponse = await CreateInstance(fixture, token, testCase);
        using var readInstantiationResponse = await instantiationResponse.Read<Instance>();
        // Verifies the instantiation response
        await verifier.Verify(
            readInstantiationResponse,
            snapshotName: "Instantiation",
            scrubbers: new Scrubbers(StringScrubber: Scrubbers.InstanceStringScrubber(readInstantiationResponse))
        );
        // Verify state of datamodels after instantiation (prefill)
        using var download1 = await fixture.Instances.Download(token, readInstantiationResponse);
        await download1.Verify(verifier, skipInstanceInSnapshot: true); // Since we snapshot the instantiation above

        if (testCase is TestCase.MultipartJsonPrefill)
            return; // AllowedContentType does not allow application/json, so we expect an error in the above response

        var instance = readInstantiationResponse.Data.Model;
        Assert.NotNull(instance);
        var scrubbers = new Scrubbers(StringScrubber: Scrubbers.InstanceStringScrubber(instance));

        var dataElement = instance.Data.First(d => d.DataType == "model");
        var initialValue = HasPrefill(testCase) ? "\"1\"" : "null";
        using var patchResponse = await fixture.Instances.PatchFormData(
            token,
            readInstantiationResponse,
            new DataPatchRequestMultiple
            {
                Patches =
                [
                    new(
                        DataElementId: Guid.Parse(dataElement.Id),
                        Patch: JsonPatchOperation.ParseList(
                            $$"""
                            [
                                { "op": "test", "path": "/property1", "value": {{initialValue}} },
                                { "op": "replace", "path": "/property1", "value": "2" },
                                { "op": "replace", "path": "/property2", "value": "2" }
                            ]
                            """
                        )
                    ),
                ],
                IgnoredValidators = null,
            }
        );
        using var readPatchResponse = await patchResponse.Read<DataPatchResponseMultiple>();
        // The patch mints a new blob version, so the instantiation-time scrubber cannot scrub it.
        var patchedInstance = readPatchResponse.Data.Model?.Instance ?? instance;
        await verifier.Verify(
            readPatchResponse,
            snapshotName: "PatchFormData",
            scrubbers: new Scrubbers(StringScrubber: Scrubbers.InstanceStringScrubber(patchedInstance))
        );

        using var processNextResponse = await fixture.Instances.ProcessNext(token, readInstantiationResponse);
        using var readProcessNextResponse = await processNextResponse.Read<AppProcessState>();
        await verifier.Verify(readProcessNextResponse, snapshotName: "ProcessNext", scrubbers: scrubbers);

        using var download2 = await fixture.Instances.Download(token, readInstantiationResponse);
        await download2.Verify(verifier);

        await verifier.Verify(await fixture.GetSnapshotAppLogs(), snapshotName: "Logs");
    }

    public static TheoryData<Auth> AllAuth() => new(Enum.GetValues<Auth>());

    [Theory]
    [MemberData(nameof(AllAuth))]
    public async Task Authentication(Auth auth)
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;
        var verifier = fixture.ScopedVerifier;
        verifier.UseTestCase(new { auth });

        var token = auth switch
        {
            Auth.OldUser => await fixture.Auth.GetOldUserToken(userId: 1337),
            Auth.OldServiceOwner => await fixture.Auth.GetOldServiceOwnerToken(),
            Auth.User => await fixture.Auth.GetUserToken(userId: 1337),
            Auth.ServiceOwner => await fixture.Auth.GetServiceOwnerToken(),
            Auth.SystemUser => await fixture.Auth.GetSystemUserToken(
                "913312465_sbs",
                "d111dbab-d619-4f15-bf29-58fe570a9ae6"
            ),
            Auth.SelfIdentifiedUser => await fixture.Auth.GetSelfIdentifiedUserToken("SelvRegistrert"),
            _ => throw new ArgumentOutOfRangeException(nameof(auth)),
        };

        var (success, data) = await fixture.Auth.IntrospectAuthentication(token);
        if (success)
            await VerifyJson(data).UseParameters(auth);
        else
            await Verify(data).UseParameters(auth);
    }

    [Fact]
    public async Task HostedServices()
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;
        var verifier = fixture.ScopedVerifier;

        var hostedServices = await fixture.HostedServices.Get();
        await VerifyJson(hostedServices);
    }

    [Fact]
    public async Task BuildOutput_IncludesModelXsd()
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;

        // The XSD validator reads models/*.xsd at runtime, so Altinn.App.Api.targets must copy them to the
        // build/publish output (what ends up in the Docker image), not just leave them in the project folder.
        var binDirectory = Path.Join(fixture.AppProjectDirectory, "bin");
        var assembly = Assert.Single(
            Directory.GetFiles(
                binDirectory,
                "Altinn.Application.For.IntegrationTesting.dll",
                SearchOption.AllDirectories
            )
        );
        var xsdPath = Path.Join(Path.GetDirectoryName(assembly), "models", "model.xsd");
        Assert.True(File.Exists(xsdPath), $"Expected {xsdPath} in the build output");
    }

    private static async Task<AppFixture.ApiResponse> CreateInstance(
        AppFixture fixture,
        string token,
        TestCase testCase
    )
    {
        return testCase switch
        {
            TestCase.SimplifiedNoPrefill => await fixture.Instances.PostSimplified(
                token,
                new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
            ),
            TestCase.SimplifiedWithPrefill => await fixture.Instances.PostSimplified(
                token,
                new InstantiationInstance
                {
                    InstanceOwner = new InstanceOwner { PartyId = "501337" },
                    Prefill = new() { { "property1", "1" }, { "property2", "1" } },
                }
            ),
            TestCase.MultipartNoPrefill => await fixture.Instances.PostMultipart(
                token,
                instanceTemplate: new Instance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
            ),
            TestCase.MultipartJsonPrefill => await fixture.Instances.PostMultipart(
                token,
                instanceTemplate: new Instance { InstanceOwner = new InstanceOwner { PartyId = "501337" } },
                dataParts: new Dictionary<string, (string, string)>
                {
                    ["model"] = ("{\"property1\":\"1\",\"property2\":\"1\"}", "application/json"),
                }
            ),
            TestCase.MultipartXmlPrefill => await fixture.Instances.PostMultipart(
                token,
                instanceTemplate: new Instance { InstanceOwner = new InstanceOwner { PartyId = "501337" } },
                dataParts: new Dictionary<string, (string, string)>
                {
                    ["model"] = (
                        """<model><property1>1</property1><property2>1</property2></model>""",
                        "application/xml"
                    ),
                }
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(testCase)),
        };
    }

    [Fact]
    public async Task AppConnectivity_Pdf()
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;

        var port = fixture.PdfHostPort.ToString();
        Assert.NotNull(port);
        var response = await fixture.Connectivity.Pdf();
        await Verify(response).AddScrubber(sb => sb.Replace(port, "<pdfPort>"));
        if (!response.Success)
        {
            _output.WriteLine(response.ResponseContent ?? "null");
            _output.WriteLine(response.Exception ?? "null");
            Assert.True(response.Success); // Connectivity is a prereq, so we fail hard here
        }
    }

    [Fact]
    public async Task AppConnectivity_Localtest()
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;

        var response = await fixture.Connectivity.Localtest();
        await Verify(response);
        Assert.True(response.Success); // Connectivity is a prereq, so we fail hard here
    }

    [Theory]
    [InlineData("Test Doc 2025.pdf", false, false)]
    [InlineData("Test Doc 2025.pdf", true, false)]
    [InlineData("Test Doc 2025.pdf", false, true)]
    [InlineData("Test Doc 2025.pdf", true, true)]
    public async Task DataUpload(string filename, bool useNewEndpoint, bool filenameQuoted)
    {
        await using var fixtureScope = await _classFixture.Get(_output, TestApps.Basic);
        var fixture = fixtureScope.Fixture;
        var verifier = fixture.ScopedVerifier;
        verifier.UseTestCase(new { useNewEndpoint, filenameQuoted });

        var token = await fixture.Auth.GetUserToken(userId: 1337);

        // Create instance
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var readInstantiationResponse = await instantiationResponse.Read<Instance>();

        // Create sample PDF data
        var pdfData = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 fake pdf content");

        // Test uploading attachment using the specified endpoint
        using var uploadResponse = await fixture.Instances.PostData(
            token,
            readInstantiationResponse,
            "attachment",
            pdfData,
            "application/pdf",
            filenameQuoted ? $"\"{filename}\"" : filename,
            useNewEndpoint
        );
        using var readUploadResponse = await uploadResponse.Read<DataPostResponse>();
        using var updatedInstance = await fixture.Instances.Get(token, readInstantiationResponse);
        using var readUpdatedInstance = await updatedInstance.Read<Instance>();

        var scrubbers = new Scrubbers(StringScrubber: Scrubbers.InstanceStringScrubber(readUpdatedInstance));
        if (!useNewEndpoint && readUploadResponse.Response.IsSuccessStatusCode)
            readUploadResponse.IncludeBodyInSnapshot = false; // The old endpoint has different body, not `DataPostResponse`, so it messes with scrubbing
        await verifier.Verify(readUploadResponse, scrubbers: scrubbers, snapshotName: "UploadResponse");
    }
}

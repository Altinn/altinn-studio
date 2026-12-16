using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class Frontend3To4Upgrade : IUpgrade
{
    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult<Finding?>(null);

    public Finding? Unsupported(AppDescription source) => null;

    public IReadOnlyList<IMigration> Migrations() =>
        [
            new FrontendAssets(),
            new FormLayoutSet(),
            new CustomReceipt(),
            new MissingSettings(),
            new Addresses(),
            new TypingDelay(),
            // A Likert scale is still a Group until its answer has been merged.
            new LikertScales(),
            new RepeatingGroups(),
            new Groups(),
            new ValidationTriggers(),
            new GroupDescriptions(),
            new AttachmentLists(),
            // Remove leftover triggers only after validation has been configured.
            new ComponentProperties(),
            new Footer(),
            new FrontendSchemas(),
            new TextDataSources(),
        ];

    public Task<Finding?> Verify(AppDescription before, AppSnapshot after, ToolFolder tools, CancellationToken token)
    {
        if (after.Description is not AppDescription.FormsApp { FrontendVersion.Major: 4 })
            return Task.FromResult<Finding?>(
                Finding.Failed(
                    "frontend.version",
                    "Index.cshtml must load frontend 4.",
                    [new Evidence(AppPath.Parse(AppPaths.Index))]
                )
            );
        return Task.FromResult<Finding?>(null);
    }
}

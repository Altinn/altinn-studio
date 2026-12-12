using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.FiksArkivSettingsMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string FiksArkivText(UpgradeFinding finding) =>
        (finding.Code, finding.Detail) switch
        {
            ("fiksArkiv.removeInlineSetting", FiksInlineSetting raw) =>
                $"Found {raw.Setting} on a line with unexpected formatting in {finding.Subject} (line {finding.Evidence[0].Line}); left "
                    + "it in place. Remove it manually: the setting no longer exists in v9"
                    + (
                        raw.Setting == FiksSetting.MoveToNextTask
                            ? ", and a Fiks Arkiv task always moves the process on when it concludes."
                            : ", and the app confirms instances only through onProcessEnd.confirm in "
                                + "applicationmetadata.json."
                    ),
            ("fiksArkiv.invalidRemoval", FiksInvalidRemoval error) =>
                $"Removing {string.Join(" and ", error.Flags.Select(r => r.Setting).Distinct())} from {finding.Subject} would "
                    + $"produce invalid JSON ({ProcessDiagnostic(error.Error)}). Left the file unchanged; remove the settings manually, they "
                    + "no longer exist in v9.",
            ("fiksArkiv.removedConfirmation", FiksFlag flag) => flag.Enabled
                ? $"Removed {flag.Handler}:{flag.Setting} (true) from {finding.Subject}. The v9 Fiks Arkiv task never "
                    + "confirms the instance; the app confirms it when the process ends with onProcessEnd.confirm in "
                    + "applicationmetadata.json, which the 'Confirmation at process end' step sets for an app with a "
                    + "Fiks Arkiv task."
                : $"Removed {flag.Handler}:{flag.Setting} (false) from {finding.Subject}. The setting no longer exists in "
                    + "v9 and the v9 Fiks Arkiv task never confirms the instance, so the behavior is unchanged.",
            ("fiksArkiv.removedAutomaticTransition", FiksFlag flag) =>
                $"Removed {flag.Handler}:{flag.Setting} (true) from {finding.Subject}. A Fiks Arkiv task in v9 always moves the "
                    + "process on when it concludes, so the setting no longer exists and the behavior is unchanged.",
            ("fiksArkiv.reviewSuccessTransition", FiksFlag flag) =>
                $"Removed {flag.Handler}:{flag.Setting} (false) from {finding.Subject}, and the behavior changes: in v8 the "
                    + "instance stayed on the Fiks Arkiv task after the archive confirmed the record, to be moved on "
                    + "by hand. In v9 the task always moves the process on with successHandling.action once the "
                    + "receipt arrives. Review what the instance was waiting for while it stayed put, and model it as "
                    + "a task after the Fiks Arkiv task if it is still needed.",
            ("fiksArkiv.reviewErrorTransition", FiksFlag flag) =>
                $"Removed {flag.Handler}:{flag.Setting} (false) from {finding.Subject}, and the behavior changes: in v8 a rejected "
                    + "archiving failed the task and left the instance for manual follow-up. In v9 the task always moves "
                    + "the process on with errorHandling.action ('reject' by default), so the process has to route that "
                    + "action: make sure an exclusive gateway follows the Fiks Arkiv task with a flow for "
                    + "[\"equals\", [\"gatewayAction\"], \"reject\"] to where someone follows the case up, and that the "
                    + "service owner has the 'reject' right in policy.xml.",
            ("fiksArkiv.unreadableProcess", ProcessReadFailure error) =>
                $"Could not parse {AppPaths.ProjectRelative(AppPaths.Process)} ({ProcessDiagnostic(error)}); skipped the Fiks Arkiv gateway check.",
            ("fiksArkiv.addGateway", FiksTaskRoute) =>
                $"The Fiks Arkiv task '{finding.Subject}' is not followed by an exclusive gateway. In v9 the task always "
                    + "moves the process on when it concludes, with the success action once the archive confirms "
                    + "the record and with 'reject' when the archiving cannot succeed, and the app refuses to "
                    + "start until a gateway right after the task separates the two. Add an exclusive gateway "
                    + "with a default flow for the confirmed case and a flow with "
                    + "[\"equals\", [\"gatewayAction\"], \"reject\"] to where someone follows a rejected case up.",
            ("fiksArkiv.addGatewayExit", FiksGatewayRoute route) =>
                $"The exclusive gateway '{route.GatewayId}' after the Fiks Arkiv task '{finding.Subject}' has fewer than two "
                    + "outgoing flows, and the v9 app refuses to start until it has at least two: a default flow "
                    + "for the confirmed case and a flow with [\"equals\", [\"gatewayAction\"], \"reject\"] to "
                    + "where someone follows a rejected case up.",
            _ => throw new InvalidDataException($"Unknown Fiks Arkiv finding {finding.Code}."),
        };
}

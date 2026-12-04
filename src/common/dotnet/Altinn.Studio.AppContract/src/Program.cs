using System;
using System.Collections.Generic;
using System.IO;
using Altinn.Studio.AppContract;
using Altinn.Studio.Common.Domain.App;

// app-contract image-labels <app directory>
//
// Prints the image's labels as name=value lines on standard output, and what decided them on standard error. Exits
// with 1 when the build has to stop, and 2 when the tool cannot run.
const int Stop = 1;
const int CannotRun = 2;

if (args is not ["image-labels", string directory])
{
    Console.Error.WriteLine("Usage: app-contract image-labels <app directory>");
    return CannotRun;
}

if (!Directory.Exists(directory))
{
    Console.Error.WriteLine($"{directory} is not a directory.");
    return CannotRun;
}

ImageLabelsResult result;
try
{
    result = ImageLabels.Decide(AppContractFile.Load(), new AppDirectory(directory));
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine($"The app's files cannot be read: {ex.Message}");
    return CannotRun;
}

Console.Error.WriteLine(Describe(result.App));
switch (result)
{
    case ImageLabelsResult.Stopped stopped:
        Console.Error.WriteLine(stopped.Reason);
        foreach (string detail in stopped.Details)
        {
            Console.Error.WriteLine($"  {detail}");
        }

        return Stop;
    case ImageLabelsResult.Decided decided:
        Console.Error.WriteLine(
            decided.Decision switch
            {
                RuntimeVersionDecision.Decided { By: DecidedBy.DeploymentFile } d =>
                    $"Runtime version {d.Version}, which deployment/app.yaml sets.",
                RuntimeVersionDecision.Decided d =>
                    $"Runtime version {d.Version}, which the app's libraries implement.",
                _ => "No runtime version: the app is legacy, and gets the setup v8 apps have.",
            }
        );
        foreach (KeyValuePair<string, string> label in decided.Labels)
        {
            Console.Out.WriteLine($"{label.Key}={label.Value}");
        }

        return 0;
    default:
        return CannotRun;
}

static string Describe(AppDescription app) =>
    app switch
    {
        AppDescription.FormApp.V8OrEarlier { AltinnApp: { } package } => $"A form app on {Package(package)}.",
        AppDescription.FormApp.V8OrEarlier => "A form app on v8 or earlier, by its app frontend.",
        AppDescription.FormApp.V9OrLater v9 => $"A form app on {Package(v9.AltinnApp)}.",
        AppDescription.FormApp.Inconsistent inconsistent =>
            $"A form app on {Package(inconsistent.AltinnApp)}, whose index page loads an app frontend of v8.",
        AppDescription.FormApp.UnknownContract unknown =>
            $"A form app whose Altinn.App version cannot be read ({unknown.Reason}).",
        _ => "Not a form app.",
    };

static string Package(AltinnAppPackage package) => $"{package.Name} {package.Version}";

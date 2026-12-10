package cmd

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"strings"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
)

const appDatamodelSubcommand = "datamodel"

var errDataModelGenerateFailed = errors.New("data model generation failed")

type appDatamodelGenerateFlags struct {
	appPath    string
	models     []string
	all        bool
	dryRun     bool
	jsonOutput bool
}

func (c *AppCommand) runDatamodel(ctx context.Context, args []string) error {
	if len(args) == 0 {
		c.out.Print(c.appDatamodelUsage())
		return nil
	}

	switch args[0] {
	case "generate":
		return c.runDatamodelGenerate(ctx, args[1:])
	case "-h", flagHelp, helpSubcmd:
		c.out.Print(c.appDatamodelUsage())
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnknownSubcommand, args[0])
	}
}

func (c *AppCommand) runDatamodelGenerate(ctx context.Context, args []string) error {
	flags, help, err := parseAppDatamodelGenerateFlags(args)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.appDatamodelGenerateUsage())
		return nil
	}

	detection, err := repocontext.DetectFromCwd(ctx, flags.appPath)
	if err != nil {
		return fmt.Errorf("detect app: %w", err)
	}
	if !detection.InAppRepo {
		return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
	}

	if ensureErr := c.server.ensure(ctx); ensureErr != nil {
		return startStudioctlServerError(ensureErr)
	}

	result, err := c.server.client.GenerateDataModels(ctx, studioctlserver.DataModelGenerate{
		ProjectFolder: detection.AppRoot,
		Models:        flags.models,
		All:           flags.all,
		DryRun:        flags.dryRun,
	})
	if err != nil {
		return fmt.Errorf("generate data models: %w", err)
	}
	if flags.jsonOutput {
		if err := printJSONOutput(c.out, "app datamodel generate", result); err != nil {
			return err
		}
	} else {
		appsvc.PrintDataModelResult(c.out, result)
	}
	if failed := result.FailedModels(); len(failed) > 0 {
		return fmt.Errorf("%w: %s", errDataModelGenerateFailed, strings.Join(failed, ", "))
	}
	return nil
}

func parseAppDatamodelGenerateFlags(args []string) (appDatamodelGenerateFlags, bool, error) {
	fs := flag.NewFlagSet("app datamodel generate", flag.ContinueOnError)
	fs.SetOutput(io.Discard)

	var flags appDatamodelGenerateFlags
	fs.StringVar(&flags.appPath, "p", "", "App directory path")
	fs.StringVar(&flags.appPath, "path", "", "App directory path")
	fs.BoolVar(&flags.all, "all", false, "Generate every data model")
	fs.BoolVar(&flags.dryRun, "dry-run", false, "Report what would change without writing")
	fs.BoolVar(&flags.jsonOutput, "json", false, "Output as JSON")

	for {
		if err := fs.Parse(args); err != nil {
			if errors.Is(err, flag.ErrHelp) {
				return flags, true, nil
			}
			return flags, false, fmt.Errorf("parsing flags: %w", err)
		}
		args = fs.Args()
		if len(args) == 0 {
			break
		}
		if err := validateDataModelName(args[0]); err != nil {
			return flags, false, err
		}
		flags.models = append(flags.models, args[0])
		args = args[1:]
	}

	switch {
	case flags.all && len(flags.models) > 0:
		return flags, false, fmt.Errorf("%w: give data model names or --all, not both", ErrInvalidFlagValue)
	case !flags.all && len(flags.models) == 0:
		return flags, false, fmt.Errorf("%w: data model name, or --all", ErrMissingArgument)
	}
	return flags, false, nil
}

func validateDataModelName(name string) error {
	lower := strings.ToLower(name)
	switch {
	case name == "", name == ".", name == "..",
		strings.ContainsAny(name, `/\`),
		strings.HasSuffix(lower, ".json"),
		strings.HasSuffix(lower, ".xsd"),
		strings.HasSuffix(lower, ".cs"):
		return fmt.Errorf(
			"%w: data model name %q: give the schema file's name without .schema.json, such as model",
			ErrInvalidFlagValue,
			name,
		)
	default:
		return nil
	}
}

func (c *AppCommand) appDatamodelUsage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s app datamodel <subcommand> [options]", osutil.CurrentBin()),
		"",
		"Work with the app's data models in App/models.",
		"",
		"Subcommands:",
		"  generate  Generate the C# class and XSD of data models from their JSON schemas",
		"",
		fmt.Sprintf("Run '%s app datamodel <subcommand> --help' for more information.", osutil.CurrentBin()),
	)
}

func (c *AppCommand) appDatamodelGenerateUsage() string {
	return joinLines(
		fmt.Sprintf(
			"Usage: %s app datamodel generate <name>... | --all [-p PATH] [--dry-run] [--json]",
			osutil.CurrentBin(),
		),
		"",
		"Generate the C# class and the XSD of each named data model from App/models/<name>.schema.json, with",
		"the generator Altinn Studio uses, and update the model's data type in the application metadata.",
		"<name> is the schema file's name without .schema.json.",
		"When a model's class is renamed, other data types that use the class get the new class reference too.",
		"The schema file is also rewritten in Altinn Studio's layout: two-space indents, LF line endings and",
		"characters outside Latin-1 escaped.",
		"App/models/<name>.metadata.json is deleted if it exists, as Altinn Studio no longer uses it.",
		"",
		"Options:",
		"  --all                 Generate every data model in App/models",
		"  -p, --path PATH       App directory path",
		"  --dry-run             Report what would change, and write nothing",
		"  --json                Output as JSON",
		"  -h, --help            Show this help",
	)
}

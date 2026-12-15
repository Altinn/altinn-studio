# UpgradeV2

The engine that `studioctl app upgrade` is moving to, and the migrations that have moved. studioctl does not use it yet. It runs [the old engine](../Upgrade) until every migration is here, and [UPGRADES.md](../../UPGRADES.md) describes that one.

## How an upgrade runs

- **The app is a snapshot that never changes.** A migration reads snapshots and changes nothing itself. The engine folds what it wrote into the next snapshot. The app before the upgrade is the first snapshot, and every migration can read it.
- **A migration declares the files it reads and edits**, and reaches them only through what it declared. It gets a file as its document from the [domain model](../../../common/dotnet/Altinn.Studio.Common/src/Domain/App), reads it with the parser of a version of the app library, and writes with the writer of a version.
- **An upgrade lists its migrations in one order, and the order is the meaning.** The result is what running them one at a time in that order gives. The engine runs at the same time those that share no file that one of them edits.
- **The engine runs every migration again on the result**, and one that would change something fails the upgrade. So a migration cannot undo another, and an upgrade can be run again on an app that is partly upgraded.
- **What takes long to work out from the app is a derived value**, worked out as a step of its own before the migrations that need it. The app's project is one, worked out once from the app before the upgrade. One that depends on files migrations edit is worked out for the app as the migration that needs it sees it, and again only when those files have changed. Without a value the migrations do without, and when working it out fails they are blocked.
- **Only derived values run tools**, such as a restore, in a private folder that the engine writes the app into. A migration never does: it asks for the value (`Needs`) and writes what the value says through writers. The folder a person has the app in is never given to a tool.
- **Nothing is written to the app's folder until a plan is applied.**

## Write a migration

Copy the shape of a sample and its test.

| Kind                        | Sample                                                                                                                                                |
| --------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------- |
| Changes one file            | [DataTypeTaskIds](V8ToV9/DataTypeTaskIds.cs), [test](../../studioctl-server-tests/UpgradeV2/DataTypeTaskIdsTests.cs)                                  |
| Changes every file of a set | [TextResourceKeys](V8ToV9/TextResourceKeys.cs), [test](../../studioctl-server-tests/UpgradeV2/TextResourceKeysTests.cs)                               |
| Changes an XML file         | [LegacyTaskTypes](V8ToV9/LegacyTaskTypes.cs), [test](../../studioctl-server-tests/UpgradeV2/ProcessMigrationsTests.cs)                                |
| Changes C# code             | [MovedNamespaces](V8ToV9/MovedNamespaces.cs), [test](../../studioctl-server-tests/UpgradeV2/MovedNamespacesTests.cs)                                  |
| Asks what a C# name means   | [AppResourcesParameterNames](V8ToV9/AppResourcesParameterNames.cs), [test](../../studioctl-server-tests/UpgradeV2/AppResourcesParameterNamesTests.cs) |
| Changes layout pages        | [Headings](V8ToV9/Headings.cs), [test](../../studioctl-server-tests/UpgradeV2/HeadingsTests.cs)                                                       |
| Changes the project file    | [RemovedPackage](V8ToV9/RemovedPackage.cs), [test](../../studioctl-server-tests/UpgradeV2/RemovedPackageTests.cs)                                     |
| Removes settings            | [ObsoleteSettings](V8ToV9/ObsoleteSettings.cs), [test](../../studioctl-server-tests/UpgradeV2/ObsoleteSettingsTests.cs)                               |
| Checks, and changes nothing | [DataTypes](V8ToV9/DataTypes.cs), [test](../../studioctl-server-tests/UpgradeV2/DataTypesTests.cs)                                                    |

- **Read what the version being left says with its parser, and write what the next version reads with its writer.** A parser gives a valid value or a problem. A migration checks nothing about how a file is written.
- **What a migration needs from a file goes into the domain model**, as a member of a parser or a writer. Designer and the analyzers read the same files. A migration that takes a document apart itself has put that knowledge where they cannot use it.
- **Leave a part that does not parse as it is, without a word.** One check for each file reports those parts, so that a person is told once.
- **Read what a still older version said with its parser too**, when that is what tells the next version's value. [LegacyTaskTypes](V8ToV9/LegacyTaskTypes.cs) reads a task type that only v7 read.
- **A layout page is its components.** A migration works on the components of a page, and on the places inside a component that the app frontend reads. It does not search a page for any object that has some name.
- **C# code is the exception to parsers and writers.** A migration gets a C# file as the compiler's syntax tree and gives it another tree. Leave everything a change does not need as it is in the tree, so that comments and spacing stay.
- **A C# file comes with what its names mean when the app's project could be loaded.** `Semantics` is the compiler's semantic model of the app as the migration sees it, or `null`. A migration must do something safe without it: decide from what the file itself says, or leave the code and tell a person. It never guesses that a name is the app library's.
- **Files a migration only moves, deletes or copies are raw files** (`RawFiles`): it gets their bytes and does not look into them. [RawFilesTests](../../studioctl-server-tests/UpgradeV2/FileOperationsTests.cs) shows how. A file whose content a migration reads or changes has a document in the domain model.
- **Read the app before the upgrade** (`ReadsSource`) for what a later migration removes. A migration that reads it waits for no other.
- **Say what was changed in a finding**, one for each thing changed, with the path the app has the file at.
- **A migration does the same when it is run again.** [UpgradeRun](../../studioctl-server-tests/UpgradeV2/UpgradeRun.cs) runs a migration in a test as the engine does, on an app that exists only in memory, and checks this.

[DesignTests](../../studioctl-server-tests/UpgradeV2/DesignTests.cs) fails when a migration reads or writes files, takes JSON apart, starts a program, or refers to the old engine.

## Move a migration from the old engine

The old migration and its tests say what the migration must do. Write it anew from that. Its structure comes from the engine it was written for, and copying it brings that engine along.

A moved migration must not break an app that the old one upgraded. It does not have to write the same bytes or say the same words.

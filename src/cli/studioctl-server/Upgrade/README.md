# Upgrade

The engine and migrations for all three kinds of `studioctl app upgrade` (`frontend-v4`, `backend-v8` and `v9`).

## How an upgrade runs

- **The app is a snapshot that never changes.** A migration reads snapshots and changes nothing itself. The engine folds what it wrote into the next snapshot. The app before the upgrade is the first snapshot, and every migration can read it.
- **A migration declares the files it reads and edits**, and reaches them only through what it declared. It gets a file as its document from the [domain model](../../../common/dotnet/Altinn.Studio.Common/src/Domain/App), reads it with the parser of a version of the app library, and writes with the writer of a version.
- **An upgrade lists its migrations in one order, and the order is the meaning.** The result is what running them one at a time in that order gives. The engine runs at the same time those that share no file that one of them edits.
- **Only a migration that requires another (`Requires`) waits for that one to complete**, and it is blocked when it does not. One that follows another (`Follows`) works on what that one kept, also when it ended for a person to finish, and is blocked only when that one was blocked or failed. A migration that only shares files with another runs after it, on the app as it is then, whether the other changed anything or not. The person's work and the next run do the rest.
- **The engine runs every migration whose changes were kept again, on the result**, with the same app before the upgrade and the same derived values, and one that would change something fails the upgrade. So a migration cannot undo another, and changes nothing more on its own result.
- **What takes long to work out from the app is a derived value**, worked out as a step of its own before the migrations that need it. The app's project is one. It is worked out once, from the app before the upgrade. Without a value the migrations do without, and when working it out fails they are blocked.
- **Derived values and the final check run tools in a private folder.** They can try a change with `AppFolder.Replace`. Before the next tool runs, the folder puts back the files of the snapshot that tool needs. A migration only asks for a value (`Needs`) and writes through writers.
- **The v9 package plan is a derived value.** A restore of the original project gives C# names their meaning. The plan chooses the framework, package versions and removals once. It raises direct pins to the app library’s minimums before restore so NuGet sees what the new versions need. The restored graph gives the dependency minimums, even when NuGet reports a downgrade. The migrations write the plan and raise pins to those minimums. After the second run, `Verify` restores the settled result once. Another package or the shared framework can supply the same assembly. The upgrade warns only when the app loses an assembly its code used, even if unrelated errors kept the original app from compiling. Both restores of the changed project allow NuGet to update its lock files. Only the final restore can contribute files to the plan, and only to refresh existing `packages.lock.json` files. No migration edits those files, so they are outside the second run. A restore error leaves the lock files alone and keeps the other edits in the plan.
- **`Verify` builds the v9 app after that restore** and lists the build errors as work for a person. The migrations say what they could not do, but only the compiler and the analyzers of the app library know whether the result builds.
- **An upgrade can refuse the app before planning** (`Preflight`). When the command selects the upgrade from the app files, it passes the snapshot it read to the engine. With an explicit kind the engine reads the app after preflight. The v9 upgrade asks `dotnet` in the app's folder which SDKs it has, since a `global.json` there chooses one, and changes nothing.
- **Nothing is written to the app's folder until a plan is applied.**

## Write a migration

Copy the shape of a sample and its test.

| Kind                        | Sample                                                                                                                                              |
| --------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------- |
| Changes one file            | [DataTypeTaskIds](V8ToV9/DataTypeTaskIds.cs), [test](../../studioctl-server-tests/Upgrade/DataTypeTaskIdsTests.cs)                                  |
| Changes every file of a set | [TextResourceKeys](V8ToV9/TextResourceKeys.cs), [test](../../studioctl-server-tests/Upgrade/TextResourceKeysTests.cs)                               |
| Changes an XML file         | [LegacyTaskTypes](V8ToV9/LegacyTaskTypes.cs), [test](../../studioctl-server-tests/Upgrade/ProcessMigrationsTests.cs)                                |
| Changes C# code             | [MovedNamespaces](V8ToV9/MovedNamespaces.cs), [test](../../studioctl-server-tests/Upgrade/MovedNamespacesTests.cs)                                  |
| Asks what a C# name means   | [AppResourcesParameterNames](V8ToV9/AppResourcesParameterNames.cs), [test](../../studioctl-server-tests/Upgrade/AppResourcesParameterNamesTests.cs) |
| Changes layout pages        | [Headings](V8ToV9/Headings.cs), [test](../../studioctl-server-tests/Upgrade/HeadingsTests.cs)                                                       |
| Changes the project file    | [RemovedPackage](V8ToV9/RemovedPackage.cs), [test](../../studioctl-server-tests/Upgrade/RemovedPackageTests.cs)                                     |
| Removes settings            | [ObsoleteSettings](V8ToV9/ObsoleteSettings.cs), [test](../../studioctl-server-tests/Upgrade/ObsoleteSettingsTests.cs)                               |
| Checks, and changes nothing | [DataTypes](V8ToV9/DataTypes.cs), [test](../../studioctl-server-tests/Upgrade/DataTypesTests.cs)                                                    |

- **Read what the version being left says with its parser, and write what the next version reads with its writer.** A parser gives a valid value or a problem. A migration checks nothing about how a file is written.
- **What a migration needs from a file goes into the domain model**, as a member of a parser or a writer. Designer and the analyzers read the same files. A migration that takes a document apart itself has put that knowledge where they cannot use it.
- **Leave a part that does not parse as it is, without a word.** One check for each file reports those parts, so that a person is told once.
- **Read what a still older version said with its parser too**, when that is what tells the next version's value. [LegacyTaskTypes](V8ToV9/LegacyTaskTypes.cs) reads a task type that only v7 read.
- **A layout page is its components.** A migration works on the components of a page, and on the places inside a component that the app frontend reads. It does not search a page for any object that has some name.
- **C# code is the exception to parsers and writers.** A migration gets a C# file as the compiler's syntax tree and gives it another tree. Leave everything a change does not need as it is in the tree, so that comments and spacing stay.
- **A C# file comes with what its names mean when the app's project could be loaded.** `Semantics` is the compiler's semantic model of the app as the migration sees it, or `null`. A migration must do something safe without it: decide from what the file itself says, or leave the code and tell a person. It never guesses that a name is the app library's.
- **Files a migration only moves, deletes or copies are raw files** (`RawFiles`): it gets their bytes and does not look into them. [RawFilesTests](../../studioctl-server-tests/Upgrade/FileOperationsTests.cs) shows how. A file whose content a migration reads or changes has a document in the domain model.
- **Read the app's description** (`ReadsApp`) for what the domain model says about the app as the migrations before yours left it, such as the line of base images it builds on. It reads the files the description is read from, so the migration runs after every one before it that edits one of them. [FormsAppBaseImages](V8ToV9/FormsAppBaseImages.cs) shows how. A migration does not describe the app from files itself.
- **Read the app before the upgrade** (`ReadsSource`) for what a later migration removes. A migration that reads it waits for no other.
- **Require the migration whose work you need**, such as the move to task folders for one that works in a task folder. A file you share with it only orders you after it.
- **Say what was changed in a finding**, one for each thing changed, with the path the app has the file at.
- **A migration does the same when it is run again.** [UpgradeRun](../../studioctl-server-tests/Upgrade/UpgradeRun.cs) runs a migration in a test as the engine does, on an app that exists only in memory, and checks this.

[DesignTests](../../studioctl-server-tests/Upgrade/DesignTests.cs) fails when a migration reads or writes files, takes JSON apart, describes the app itself, starts a program, or refers to the host.

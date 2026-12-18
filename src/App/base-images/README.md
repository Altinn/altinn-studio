# Forms app base images

The images a v9 app builds on: `forms-app-dotnet-build` for the build stage and `forms-app-dotnet` for the last.
Studio owns them, so a fix to .NET, its time zone and globalization data or the user an app runs as reaches every app
at its next build, without a change in the app.

- They wrap Microsoft's Ubuntu Chiseled images. The last stage's image has no shell, so an app's last stage only copies
  files.
- The [app chart](../../../charts/app/README.md) runs a v9 app as the user these images have.
- Each folder is a tag apps name: the app libraries' major, then the .NET version. A new .NET version gets a folder of
  its own, so the old one keeps getting fixes while apps move.
- An app's image inherits their labels: the immutable tag, the tag apps name and when the images' source was committed,
  which sorts. The deploy reads them, with the names in [the app contract](../../common/app-contract/app-contract.json).
- The deploy build builds an app without a Dockerfile with its folder's `app.Dockerfile`, which copies the app's
  repository and publishes `App/App.csproj`.

## Updates

A change to an image reaches every app at its next build, so a person approves each update of Microsoft's images once
the smoke test has passed. [deploy-runtime-app-base-images.yaml](../../../.github/workflows/deploy-runtime-app-base-images.yaml)
publishes the images when the change reaches `main`.

# CisApp.1

A desktop app for macOS, Windows and Linux, written with [Cis](https://github.com/ahpxex/Cis).

```sh
dotnet run                                              # open it
dotnet watch run --non-interactive                      # open it, and see each saved change in the running window
dotnet publish -c Release -r osx-arm64                  # compile it to native code (also win-x64, linux-x64, …)
dotnet publish -c Release -r osx-arm64 -p:CisPackages=true
```

The last one also makes what you hand out, in `packages/` beside the published folder: a disk image on macOS, an
installer on Windows, `.deb`, `.rpm` and `.AppImage` packages on Linux, and on each the archive its updates download.
Publish on the system you publish for. `CisApp.1.csproj` holds the app's name, identifier, version and icon.

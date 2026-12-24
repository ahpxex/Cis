using Cis.PackageTool;

// Makes what a Cis app is handed out as, from what dotnet publish wrote.
//
//   cis-package build DESCRIPTION
//       Makes the packages a description asks for (AppDescription). An app doesn't call this itself: it sets
//       CisPackages, in its project or on the command line, and dotnet publish does (build/Cis.targets, which says what
//       each property is):
//
//           dotnet publish -c Release -r linux-x64 -p:CisPackages=true
//
//       writes, in the packages folder beside the published files, every kind the platform has:
//
//           osx-*     dmg        a disk image with the app and a link to Applications
//           win-*     setup      an installer that needs no administrator
//           linux-*   deb, rpm   packages for Debian and Ubuntu, for Fedora, RHEL and openSUSE
//                     appimage   one executable file
//           any       archive    what the app's updates download (cis-update release takes it)
//
//       A dmg is made on macOS only; the others on any system the app can be published on.
//
//   cis-package icons PICTURE.png [--out FOLDER] [--only icns|ico|png]
//       Writes the icon files of every platform from one square PNG, 1024 pixels across at best: AppIcon.icns,
//       AppIcon.ico and AppIcon.png, in FOLDER (the current one unless given). An app that sets CisIcon to the picture
//       has this done as it is built.
//
// Exit code 0 is success, 1 a failure (said on stderr), 2 a wrong command line.

return Tool.Run(args, Console.Out, Console.Error);

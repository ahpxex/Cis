namespace Cis.PackageTool;

/// <summary>The commands of <c>cis-package</c> (Program.cs says what each does).</summary>
internal static class Tool
{
    private sealed class UsageException(string message) : Exception(message);

    /// <summary>Runs one command: 0 when it succeeded, 1 when it failed, 2 when the command line is wrong.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, ICommandRunner? runner = null)
    {
        try
        {
            switch (args)
            {
                case ["build", var description]:
                    foreach (var package in Build(AppDescription.Read(description), runner ?? new CommandRunner(), output.WriteLine))
                    {
                        output.WriteLine($"{Path.GetFullPath(package)} ({new FileInfo(package).Length:N0} bytes)");
                    }
                    break;
                case ["icons", var picture, .. var rest]:
                    Icons(picture, rest, output);
                    break;
                default:
                    throw new UsageException("Give a command: build DESCRIPTION, or icons PICTURE.png [--out FOLDER] [--only icns|ico|png].");
            }
            return 0;
        }
        catch (UsageException ex)
        {
            error.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            // A line of this form is the build's own error to MSBuild.
            error.WriteLine($"cis-package : error CISPKG : {ex.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    /// <summary>The kinds of package each platform has, in the order they are made.</summary>
    private static string[] FormatsOf(string runtimeIdentifier) => runtimeIdentifier.Split('-')[0] switch
    {
        "osx" => ["archive", "dmg"],
        "win" => ["archive", "setup"],
        "linux" => ["archive", "deb", "rpm", "appimage"],
        _ => throw new PackageException($"There are no packages for {runtimeIdentifier}."),
    };

    /// <summary>Makes the packages <paramref name="app"/> asks for that its platform has; their paths.</summary>
    internal static IReadOnlyList<string> Build(AppDescription app, ICommandRunner runner, Action<string> say, Func<string, byte[]>? runtime = null)
    {
        string[] known = ["archive", "dmg", "setup", "deb", "rpm", "appimage"];
        var asked = app.Formats;
        if (asked.FirstOrDefault(f => f is not "true" && !known.Contains(f)) is { } unknown) throw new PackageException($"There is no kind of package '{unknown}' (CisPackages): true, or {string.Join(", ", known)}.");
        // One project asks for all it wants, for every platform it is published for: each publish makes its own.
        var formats = FormatsOf(app.RuntimeIdentifier).Where(f => asked.Contains("true") || asked.Contains(f)).ToList();
        if (formats.Count == 0) return [];
        _ = Directory.CreateDirectory(app.Output);
        var time = AppDescription.Time();
        return app.RuntimeIdentifier.Split('-')[0] switch
        {
            "osx" => BuildMac(app, formats, runner, say),
            "win" => BuildWindows(app, formats, runner, time),
            _ => BuildLinux(app, formats, time, say, runtime ?? (architecture => AppImageRuntime.Get(architecture, app.AppImageRuntimeFile, Cache(), AppImageRuntime.Download))),
        };
    }

    private static List<string> BuildMac(AppDescription app, List<string> formats, ICommandRunner runner, Action<string> say)
    {
        if (!OperatingSystem.IsMacOS()) throw new PackageException("A macOS app is packaged on macOS: signing it, and the disk image, are done by the system's own tools.");
        if (!Directory.Exists(app.App)) throw new PackageException($"The app's bundle {app.App} isn't there.");
        if (app.SignIdentity is null) say($"Note: {app.Name} is signed ad hoc: macOS refuses to open it once it is downloaded, until the user allows it in Privacy & Security. Set CisCodeSignIdentity and CisNotaryProfile to sign it as yours and have Apple notarize it.");
        MacSigning.NotarizeApp(app, runner, say);
        var made = new List<string>();
        if (formats.Contains("archive"))
        {
            var path = Path.Combine(app.Output, $"{app.FileName}-{app.Version}-macos-{MacSigning.Architecture(app)}.zip");
            File.Delete(path);
            MacSigning.ZipApp(app, path, runner);
            made.Add(path);
        }
        if (formats.Contains("dmg"))
        {
            var path = DiskImage.Write(app, app.Output, runner);
            MacSigning.SignAndNotarize(app, path, runner, say);
            made.Add(path);
        }
        return made;
    }

    private static List<string> BuildWindows(AppDescription app, List<string> formats, ICommandRunner runner, DateTimeOffset time)
    {
        if (!Directory.Exists(app.App)) throw new PackageException($"The app's folder {app.App} isn't there.");
        var signTool = new Lazy<string>(Authenticode.FindSignTool);
        Authenticode.SignFolder(app, runner, () => signTool.Value);
        var made = new List<string>();
        var archive = Path.Combine(app.Output, $"{app.FileName}-{app.Version}-windows-{WindowsSetup.Architecture(app)}.zip");
        WindowsSetup.Zip(app, archive, time);
        if (formats.Contains("archive")) made.Add(archive);
        if (formats.Contains("setup"))
        {
            var setup = WindowsSetup.Write(app, app.Output, archive);
            Authenticode.Sign(app, setup, runner, () => signTool.Value);
            made.Add(setup);
        }
        if (!formats.Contains("archive")) File.Delete(archive);
        return made;
    }

    private static List<string> BuildLinux(AppDescription app, List<string> formats, DateTimeOffset time, Action<string> say, Func<string, byte[]> runtime) =>
        formats.ConvertAll(format => format switch
        {
            "archive" => UpdateArchive.WriteLinux(app, app.Output, time),
            "deb" => DebPackage.Write(app, new PackageTree(app), app.Output, time, say),
            "rpm" => RpmPackage.Write(app, new PackageTree(app), app.Output, time),
            _ => AppImage.Write(app, new PackageTree(app), app.Output, time, runtime),
        });

    /// <summary>Where what was downloaded is kept between builds: the user's cache folder.</summary>
    private static string Cache()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var caches = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Caches")
            : Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } cache ? cache : Path.Combine(home, ".cache");
        return Path.Combine(caches, "cis-package");
    }

    private static void Icons(string picture, string[] options, TextWriter output)
    {
        var folder = ".";
        string? only = null;
        for (var i = 0; i < options.Length; i += 2)
        {
            if (i + 1 == options.Length) throw new UsageException($"{options[i]} needs a value, or isn't an option (--out, --only).");
            if (options[i] == "--out") folder = options[i + 1];
            else if (options[i] == "--only" && options[i + 1] is "icns" or "ico" or "png") only = options[i + 1];
            else throw new UsageException($"icons takes --out FOLDER and --only icns, ico or png, not {options[i]} {options[i + 1]}.");
        }
        var bitmap = IconSet.Read(picture);
        _ = Directory.CreateDirectory(folder);
        foreach (var (kind, write) in (ReadOnlySpan<(string, Func<byte[]>)>)
            [("icns", () => IconSet.Icns(bitmap)), ("ico", () => IconSet.Ico(bitmap)), ("png", () => IconSet.Png(bitmap))])
        {
            if (only is not null && only != kind) continue;
            var path = Path.Combine(folder, $"AppIcon.{kind}");
            File.WriteAllBytes(path, write());
            output.WriteLine(path);
        }
    }
}

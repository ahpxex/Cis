using System.Diagnostics;
using System.Text;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Little app bundles made in temporary folders for the updater's tests, signed ad hoc with <c>codesign --sign -</c>
/// and zipped with <c>ditto</c> as a publisher would: never an installed app, never LaunchServices.
/// </summary>
internal static class TestBundles
{
    public const string Identifier = "io.github.ahpxex.cis.updatetest";

    /// <summary>
    /// Makes <paramref name="name"/>.app in <paramref name="folder"/>: a Mach-O executable (a copy of <c>/usr/bin/true</c>,
    /// which only has to be on disk), an Info.plist, a resource and a link to it, and an assembly-like file that isn't
    /// Mach-O, so codesign keeps its signature in extended attributes (as an app published without NativeAOT has).
    /// </summary>
    public static string Make(string folder, string version, string name = "Notes", string identifier = Identifier, bool sign = true, string resource = "hello")
    {
        var bundle = System.IO.Path.Combine(folder, name + ".app");
        var contents = System.IO.Path.Combine(bundle, "Contents");
        Directory.CreateDirectory(System.IO.Path.Combine(contents, "MacOS"));
        Directory.CreateDirectory(System.IO.Path.Combine(contents, "Resources"));
        File.Copy("/usr/bin/true", System.IO.Path.Combine(contents, "MacOS", name));
        File.WriteAllText(System.IO.Path.Combine(contents, "Resources", "greeting.txt"), resource);
        File.CreateSymbolicLink(System.IO.Path.Combine(contents, "Resources", "link.txt"), "greeting.txt");
        File.WriteAllText(System.IO.Path.Combine(contents, "MacOS", "Library.dll"), "not Mach-O");
        File.WriteAllText(System.IO.Path.Combine(contents, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleIdentifier</key><string>{identifier}</string>
              <key>CFBundleExecutable</key><string>{name}</string>
              <key>CFBundlePackageType</key><string>APPL</string>
              <key>CFBundleShortVersionString</key><string>{version}</string>
            </dict>
            </plist>
            """);
        // The copy carries Apple's signature of /usr/bin/true: replaced below, or taken off for an unsigned bundle.
        if (!sign) Run("/usr/bin/codesign", "--remove-signature", System.IO.Path.Combine(contents, "MacOS", name));
        if (sign)
        {
            // As Cis.targets signs a bundle: the files beside the executable one by one, then the bundle.
            Run("/usr/bin/codesign", "--sign", "-", System.IO.Path.Combine(contents, "MacOS", "Library.dll"));
            Run("/usr/bin/codesign", "--force", "--sign", "-", bundle);
        }
        return bundle;
    }

    /// <summary>Zips <paramref name="bundle"/> with its folder, as a publisher does; <paramref name="sequester"/> puts the attributes under __MACOSX.</summary>
    public static string Zip(string bundle, string zip, bool sequester = false)
    {
        string[] args = sequester ? ["-c", "-k", "--sequesterRsrc", "--keepParent", bundle, zip] : ["-c", "-k", "--keepParent", bundle, zip];
        Run("/usr/bin/ditto", args);
        return zip;
    }

    /// <summary>The bundle's version, as its Info.plist says.</summary>
    public static string VersionOf(string bundle)
    {
        var text = File.ReadAllText(System.IO.Path.Combine(bundle, "Contents", "Info.plist"));
        var at = text.IndexOf("<key>CFBundleShortVersionString</key><string>", StringComparison.Ordinal) + "<key>CFBundleShortVersionString</key><string>".Length;
        return text[at..text.IndexOf("</string>", at, StringComparison.Ordinal)];
    }

    /// <summary>Whether <c>codesign</c> itself finds the bundle valid, strictly.</summary>
    public static bool CodesignVerifies(string bundle) => Run("/usr/bin/codesign", ["--verify", "--strict", "--deep", bundle], check: false) == 0;

    public static int Run(string program, params string[] args) => Run(program, args, check: true);

    private static int Run(string program, string[] args, bool check)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, e) => error.AppendLine(e.Data);
        process.OutputDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill();
            throw new TimeoutException($"{program} took over a minute.");
        }
        process.WaitForExit();
        if (check && process.ExitCode != 0) throw new InvalidOperationException($"{program} {string.Join(' ', args)} failed ({process.ExitCode}): {error}");
        return process.ExitCode;
    }
}

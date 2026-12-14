using System.Security.Cryptography;
using Cis.UpdateTool;

namespace Cis.Updates.Tests;

/// <summary>cis-update, the publisher's side: what it signs is what an app believes.</summary>
public sealed class ToolTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-update-tool-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File(string name) => Path.Combine(_folder, name);

    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = Tool.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void A_key_made_signs_releases_an_app_carrying_its_public_key_believes()
    {
        var (code, output, _) = Run("keygen", File("key.pem"));
        Assert.Equal(0, code);
        var publicKey = UpdatePublicKey.Parse(output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1]);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File("key.pem")));
        // Never written over.
        Assert.Equal(1, Run("keygen", File("key.pem")).Code);
        Assert.Equal(publicKey.ToBase64() + Environment.NewLine, Run("public-key", "--key", File("key.pem")).Output);

        var arm = RandomNumberGenerator.GetBytes(5000);
        var universal = RandomNumberGenerator.GetBytes(7000);
        System.IO.File.WriteAllBytes(File("Notes-arm64.zip"), arm);
        System.IO.File.WriteAllBytes(File("Notes.zip"), universal);
        System.IO.File.WriteAllText(File("notes.txt"), "Faster.\n");
        const string Address = "https://updates.example.org/notes/feed.json";

        Assert.Equal(0, Run("release", File("feed.json"), "--address", Address, "--app", Feeds.App, "--version", "1.1.0", "--key", File("key.pem"),
            "--archive", $"macos-arm64={File("Notes-arm64.zip")}", "--minimum-os", "macos-arm64=13", "--notes", File("notes.txt"), "--expires-in", "30").Code);
        Assert.Equal(0, Run("release", File("feed.json"), "--address", Address, "--app", Feeds.App, "--version", "1.2.0", "--key", File("key.pem"),
            "--archive", $"macos={File("Notes.zip")}", "--url", "macos=https://cdn.example.net/n.zip", "--published", "now").Code);

        var feed = SignedFeed.Read(System.IO.File.ReadAllBytes(File("feed.json")), [publicKey], new Uri(Address));
        Assert.Equal(["1.2.0", "1.1.0"], feed.Releases.Select(r => r.Version.Text));
        Assert.NotNull(feed.Expires);
        var first = feed.Releases[1].Assets[0];
        Assert.Equal(new Uri("https://updates.example.org/notes/Notes-arm64.zip"), first.Url);
        Assert.Equal(new Version(13, 0), first.MinimumOS);
        Assert.Equal(SHA256.HashData(arm), first.Sha256.ToArray());
        Assert.Equal("Faster.", feed.Releases[1].Notes);
        Assert.Equal(new Uri("https://cdn.example.net/n.zip"), feed.Releases[0].Assets[0].Url);
        Assert.Equal(universal.Length, feed.Releases[0].Assets[0].Size);

        var verified = Run("verify", File("feed.json"), "--address", Address, "--trust", publicKey.ToBase64(), "--archive", $"macos={File("Notes.zip")}");
        Assert.Equal(0, verified.Code);
        Assert.Contains("is the macos archive of 1.2.0", verified.Output, StringComparison.Ordinal);
        // The wrong file, or a stranger's key, fails.
        Assert.Equal(1, Run("verify", File("feed.json"), "--address", Address, "--trust", publicKey.ToBase64(), "--archive", $"macos={File("Notes-arm64.zip")}").Code);
        Assert.Equal(1, Run("verify", File("feed.json"), "--address", Address, "--trust", Feeds.Stranger.PublicKey.ToBase64()).Code);
        Assert.Contains("\"version\": \"1.2.0\"", Run("show", File("feed.json")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_feed_signed_by_another_key_isnt_added_to_unless_trusted_and_then_is_signed_by_the_new_one()
    {
        System.IO.File.WriteAllText(File("old.pem"), Feeds.Stranger.ToPem());
        System.IO.File.WriteAllText(File("new.pem"), Feeds.Publisher.ToPem());
        System.IO.File.WriteAllBytes(File("a.zip"), [1, 2, 3]);
        const string Address = "https://updates.example.org/feed.json";
        string[] release = ["release", File("feed.json"), "--address", Address, "--app", Feeds.App, "--archive", $"macos={File("a.zip")}"];
        Assert.Equal(0, Run([.. release, "--version", "1.0.0", "--key", File("old.pem")]).Code);

        var refused = Run([.. release, "--version", "1.1.0", "--key", File("new.pem")]);
        Assert.Equal(1, refused.Code);
        Assert.Contains("isn't signed by the app's publisher", refused.Error, StringComparison.Ordinal);

        // Moving keys: both sign, so apps of either key read it.
        Assert.Equal(0, Run([.. release, "--version", "1.1.0", "--key", File("new.pem"), "--key", File("old.pem")]).Code);
        _ = SignedFeed.Open(System.IO.File.ReadAllBytes(File("feed.json")), [Feeds.Stranger.PublicKey]);
        _ = SignedFeed.Open(System.IO.File.ReadAllBytes(File("feed.json")), [Feeds.Publisher.PublicKey]);
    }

    [Fact]
    public void A_hand_written_feed_is_signed_as_it_is_and_a_wrong_command_line_says_why()
    {
        var json = Feeds.Feed(Feeds.Release("1.0.0", Feeds.Asset("macos"))).ToJson();
        System.IO.File.WriteAllBytes(File("feed-source.json"), json);
        System.IO.File.WriteAllText(File("key.pem"), Feeds.Publisher.ToPem());
        Assert.Equal(0, Run("sign", File("feed-source.json"), "--out", File("feed.json"), "--key", File("key.pem")).Code);
        Assert.Equal(json, SignedFeed.Open(System.IO.File.ReadAllBytes(File("feed.json")), [Feeds.Publisher.PublicKey]));

        System.IO.File.WriteAllText(File("bad.json"), "{ \"format\": 1 }");
        Assert.Equal(1, Run("sign", File("bad.json"), "--out", File("x.json"), "--key", File("key.pem")).Code);
        Assert.False(System.IO.File.Exists(File("x.json")));

        Assert.Equal(2, Run().Code);
        Assert.Equal(2, Run("frobnicate").Code);
        Assert.Equal(2, Run("sign", File("feed-source.json"), "--out", File("x.json"), "--colour", "red").Code);
        Assert.Equal(2, Run("release", File("feed.json"), "--address", "http://example.org/feed.json", "--app", "a", "--version", "1.0.0", "--key", File("key.pem"), "--archive", "macos=x").Code);
        Assert.Equal(2, Run("release", File("feed.json"), "--address", "https://example.org/feed.json", "--app", "a", "--version", "1.0", "--key", File("key.pem"), "--archive", "macos=x").Code);
    }
}

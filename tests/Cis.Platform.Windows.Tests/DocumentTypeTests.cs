using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's document types, against the registry itself but in a key of the tests' own under the user's (deleted
/// after) standing for the user's classes, never those: no type is really registered.
/// </summary>
public sealed class DocumentTypeTests : IDisposable
{
    private const string App = "Cis Books";
    private const string AppId = "dev.cis.books";
    private const string Executable = @"C:\Program Files\Cis Books\Cis Books.exe";
    private readonly string _classes = $@"Software\Cis tests {Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_classes, throwOnMissingSubKey: false);

    private static Func<string, object?> Options(string declared, string? imported = null) =>
        name => name switch { "Cis.DocumentTypes" => declared, "Cis.ImportedTypes" => imported, _ => null };

    [Fact]
    public void A_types_extensions_are_its_own_and_its_imported_content_types_and_one_without_any_is_left_out()
    {
        var types = WinDocumentTypes.Declared(Options(
            "org.idpf.epub-container||Viewer|Alternate|EPUB Book;public.plain-text|TXT, text|Editor||Text;public.image||Viewer||Image",
            "org.idpf.epub-container|epub,EPUB;com.example.other|other"), App);
        Assert.Equal([
            new("CisBooks.EPUBBook", "EPUB Book", ["epub"], false),
            new("CisBooks.Text", "Text", ["txt", "text"], true),
        ], types, (a, b) => a.ProgId == b.ProgId && a.Name == b.Name && a.Extensions.SequenceEqual(b.Extensions) && a.IsDefault == b.IsDefault);
    }

    [Fact]
    public void A_type_whose_role_or_rank_is_none_isnt_told_of_and_the_ranks_that_take_an_extension_with_no_app_are_owner_and_default()
    {
        var types = WinDocumentTypes.Declared(Options("|a|None||A;|b|Viewer|None|B;|c|Viewer|Owner|C;|d|Viewer|Default|D;|e|Viewer|Alternate|E;|f|||;bad"), App);
        Assert.Equal(["C", "D", "E"], types.Select(type => type.Name));
        Assert.Equal([true, true, false], types.Select(type => type.IsDefault));
        Assert.Empty(WinDocumentTypes.Declared(_ => null, App));
    }

    [Fact]
    public void A_program_id_is_the_apps_and_the_types_letters_and_digits_within_the_length_one_has_and_each_is_another()
    {
        Assert.Equal("CisBooks.EPUBBook", WinDocumentTypes.ProgId("Cis Books", "EPUB Book"));
        Assert.Equal("App.N3DModel", WinDocumentTypes.ProgId("—", "3D Model"));
        Assert.True(WinDocumentTypes.ProgId(new string('a', 60), new string('b', 60)).Length <= 39);
        var types = WinDocumentTypes.Declared(Options("|a|||A Doc;|b|||A-Doc"), App);
        Assert.Equal(["CisBooks.ADoc", "CisBooks.ADoc2"], types.Select(type => type.ProgId));
    }

    [Fact]
    public void Registering_writes_the_program_id_and_puts_it_in_each_extensions_open_with_list_and_as_its_app_where_it_has_none()
    {
        // .text has an app of its own already, and stays its.
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classes}\.text"))
            key.SetValue("", "txtfile");
        WinDocumentTypes.DocumentType[] types = [new("CisBooks.EPUBBook", "EPUB Book", ["epub"], false), new("CisBooks.Text", "Text", ["txt", "text"], true)];
        Assert.True(WinDocumentTypes.Register(types, App, Executable, AppId, _classes));

        Assert.Equal("EPUB Book", Read(@"CisBooks.EPUBBook", ""));
        Assert.Equal(App, Read(@"CisBooks.EPUBBook", "CisApp"));
        Assert.Equal($"\"{Executable}\",0", Read(@"CisBooks.EPUBBook\DefaultIcon", ""));
        Assert.Equal($"\"{Executable}\" --cis-open-file \"%1\"", Read(@"CisBooks.EPUBBook\shell\open\command", ""));
        // The app's id, which the documents opened with it are filed under (its jump list's Recent category).
        Assert.Equal(AppId, Read(@"CisBooks.EPUBBook", "AppUserModelID"));
        using (var list = Registry.CurrentUser.OpenSubKey($@"{_classes}\.epub\OpenWithProgids")!)
        {
            Assert.Equal(RegistryValueKind.None, list.GetValueKind("CisBooks.EPUBBook"));
        }
        Assert.Null(Read(".epub", ""));
        Assert.Equal("CisBooks.Text", Read(".txt", ""));
        Assert.Equal("txtfile", Read(".text", ""));
        Assert.NotNull(Registry.CurrentUser.OpenSubKey($@"{_classes}\.text\OpenWithProgids")?.GetValue("CisBooks.Text"));

        Assert.False(WinDocumentTypes.Register(types, App, Executable, AppId, _classes));
    }

    [Fact]
    public void A_program_id_the_app_wrote_follows_the_executable_and_one_another_program_holds_is_left_alone_with_its_type()
    {
        WinDocumentTypes.DocumentType[] types = [new("CisBooks.EPUBBook", "EPUB Book", ["epub"], true)];
        _ = WinDocumentTypes.Register(types, App, @"D:\Old\Cis Books.exe", null, _classes);
        Assert.True(WinDocumentTypes.Register(types, App, Executable, AppId, _classes));
        Assert.Equal($"\"{Executable}\" --cis-open-file \"%1\"", Read(@"CisBooks.EPUBBook\shell\open\command", ""));

        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classes}\Other.Type"))
            key.SetValue("CisApp", "Another App");
        Assert.False(WinDocumentTypes.Register([new("Other.Type", "Other", ["oth"], true)], App, Executable, AppId, _classes));
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_classes}\.oth"));
    }

    private string? Read(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_classes}\{path}");
        return key?.GetValue(name) as string;
    }
}

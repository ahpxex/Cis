using Cis.Books;
using Cis.Desktop;

// Cis.Books [--library <folder>] [book.epub ...]: opens the library (the user's own, unless another folder is given)
// and adds the books named.
var folder = BooksApp.DefaultFolder;
var imports = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--library" && i + 1 < args.Length) folder = args[++i];
    else imports.Add(Path.GetFullPath(args[i]));
}
DesktopApp.Run(new BooksApp(folder, imports));

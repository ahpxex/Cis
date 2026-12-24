using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Cis.Desktop.Tests;

/// <summary>
/// Windows' libraries are loaded from its system folder alone: by default .NET looks beside the assembly or the
/// executable first, where a file of a library's name would run as the app (in Downloads, beside an installer, a web page
/// can put one). Read from the assemblies an app gets, so a new native call without the rule is found on any system.
/// </summary>
public sealed class WindowsLibrariesTests
{
    [Fact]
    public void Every_native_call_to_Windows_looks_in_the_systems_folder_alone()
    {
        var calling = new List<string>();
        foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, "Cis.*.dll"))
        {
            // The repository's test support isn't in what an app gets.
            if (Path.GetFileName(path) == "Cis.Testing.dll") continue;
            using var file = new PEReader(File.OpenRead(path));
            var metadata = file.GetMetadataReader();
            var whole = IsSystemOnly(metadata, metadata.GetAssemblyDefinition().GetCustomAttributes());
            foreach (var method in metadata.MethodDefinitions.Select(metadata.GetMethodDefinition))
            {
                var import = method.GetImport();
                if (import.Module.IsNil) continue;
                var library = metadata.GetString(metadata.GetModuleReference(import.Module).Name);
                if (!library.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !library.EndsWith(".drv", StringComparison.OrdinalIgnoreCase)) continue;
                calling.Add(Path.GetFileName(path));
                Assert.True(whole || IsSystemOnly(metadata, method.GetCustomAttributes()), $"{Path.GetFileName(path)}: {metadata.GetString(method.Name)} of {library} has no DefaultDllImportSearchPaths(System32).");
            }
        }
        // The assembly with the calls was among them.
        Assert.Contains("Cis.Interop.Windows.dll", calling);
    }

    private static bool IsSystemOnly(MetadataReader metadata, CustomAttributeHandleCollection attributes)
    {
        foreach (var attribute in attributes.Select(metadata.GetCustomAttribute))
        {
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var type = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (type.Kind != HandleKind.TypeReference || metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)type).Name) != nameof(DefaultDllImportSearchPathsAttribute)) continue;
            // An attribute's value: a prolog of 1, then its argument.
            var value = metadata.GetBlobReader(attribute.Value);
            return value.ReadUInt16() == 1 && (DllImportSearchPath)value.ReadInt32() == DllImportSearchPath.System32;
        }
        return false;
    }
}

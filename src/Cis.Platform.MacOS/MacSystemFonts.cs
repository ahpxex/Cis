using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;
using static Cis.Interop.ObjC.CoreFoundation;

namespace Cis.Platform.MacOS;

/// <summary>
/// The installed fonts as CoreText lists them. Only descriptors are read (file URL, PostScript and family names,
/// instance axis values); no font is opened through CoreText.
/// </summary>
/// <remarks>
/// Uses only CoreFoundation and CoreText calls, which are thread-safe and autorelease nothing, so it works from any
/// thread without the event loop. Descriptors without a file (fonts CoreText synthesizes, such as its fallback
/// cascades' placeholders) are left out.
/// </remarks>
internal sealed unsafe partial class MacSystemFonts : ISystemFonts
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const ulong ReadOnlyFlag = 1; // ST_RDONLY
    private const uint RestrictedFlag = 0x00080000; // SF_RESTRICTED
    private const uint CommonFlagsAttribute = 0x00040000; // ATTR_CMN_FLAGS
    private const string DataVolume = "/System/Volumes/Data";

    public IReadOnlyList<SystemFont> GetFonts()
    {
        var collection = CoreText.CTFontCollectionCreateFromAvailableFonts(0);
        if (collection == 0) return [];
        try
        {
            return DescribeAll(CoreText.CTFontCollectionCreateMatchingFontDescriptors(collection));
        }
        finally
        {
            CFRelease(collection);
        }
    }

    public IReadOnlyList<SystemFont> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        if (familyName.Length == 0) return [];
        nint name = 0, attributes = 0, descriptor = 0, mandatory = 0;
        try
        {
            name = CreateString(familyName);
            var key = CoreText.FamilyNameAttribute;
            attributes = CFDictionaryCreate(0, &key, &name, 1, TypeDictionaryKeyCallBacks, TypeDictionaryValueCallBacks);
            descriptor = CoreText.CTFontDescriptorCreateWithAttributes(attributes);
            mandatory = CFSetCreate(0, &key, 1, TypeSetCallBacks);
            // CoreText matches the family's name without case, and its localized names.
            return DescribeAll(CoreText.CTFontDescriptorCreateMatchingFontDescriptors(descriptor, mandatory));
        }
        finally
        {
            Release(mandatory);
            Release(descriptor);
            Release(attributes);
            Release(name);
        }
    }

    public SystemFont? GetInterfaceFont()
    {
        var font = CoreText.CTFontCreateUIFontForLanguage(CoreText.UIFontSystem, 0, 0);
        if (font == 0) return null;
        var descriptor = CoreText.CTFontCopyFontDescriptor(font);
        CFRelease(font);
        if (descriptor == 0) return null;
        try
        {
            if (Describe(descriptor) is not { } system) return null;
            // CoreText sets the optical size from the size the font was made at; layout sets it per size instead.
            var variations = system.Variations.Where(v => v.Tag != "opsz").ToArray();
            return new SystemFont(system.Path, system.PostScriptName, system.FamilyName, variations, system.IsImmutable);
        }
        finally
        {
            CFRelease(descriptor);
        }
    }

    public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        nint url = 0, descriptors = 0, ctFont = 0, tag = 0, languages = 0;
        try
        {
            // The face is made from its own file: made by name, the interface font becomes CoreText's virtual system
            // font, whose cascade lists virtual fonts without files.
            url = CreateFileUrl(font.Path);
            if (url == 0) return [];
            descriptors = CoreText.CTFontManagerCreateFontDescriptorsFromURL(url);
            if (descriptors == 0) return [];
            var descriptor = FindByName(descriptors, font.PostScriptName);
            if (descriptor == 0) return [];
            ctFont = CoreText.CTFontCreateWithFontDescriptor(descriptor, 12, 0);
            if (ctFont == 0) return [];
            if (language.Length > 0) tag = CreateString(language);
            languages = CFArrayCreate(0, &tag, tag == 0 ? 0 : 1, TypeArrayCallBacks);
            // Entries without files (such as a virtual symbols font) are left out by Describe; CoreText's cascade
            // ends without a last-resort font.
            return DescribeAll(CoreText.CTFontCopyDefaultCascadeListForLanguages(ctFont, languages));
        }
        finally
        {
            Release(languages);
            Release(tag);
            Release(ctFont);
            Release(descriptors);
            Release(url);
        }
    }

    /// <summary>The descriptor in <paramref name="descriptors"/> (a <c>CFArray</c>) with the PostScript name, or else the first; 0 when empty.</summary>
    private static nint FindByName(nint descriptors, string postScriptName)
    {
        var count = CFArrayGetCount(descriptors);
        for (nint i = 0; i < count; i++)
        {
            var descriptor = CFArrayGetValueAtIndex(descriptors, i);
            if (CopyString(descriptor, CoreText.NameAttribute) == postScriptName) return descriptor;
        }
        return count > 0 ? CFArrayGetValueAtIndex(descriptors, 0) : 0;
    }

    /// <summary>
    /// Whether the file at <paramref name="path"/> is on the read-only volume the system booted from (the sealed
    /// system volume), whose contents cannot change and which cannot go away while the app runs; false if that
    /// cannot be told.
    /// </summary>
    /// <remarks>
    /// Read-only alone is not enough: a read-only disk image can be ejected, and a read-only network share can change
    /// on its server. The path does not tell either, since parts of <c>/System</c> are firmlinks into the writable
    /// data volume; and CoreFoundation's volume-is-read-only resource key answers false even for the system volume.
    /// So the file system itself is asked, and must be the root one.
    /// </remarks>
    internal static bool IsOnSystemVolume(string path)
    {
        Statvfs file, root;
        return statvfs(path, &file) == 0 && (file.Flag & ReadOnlyFlag) != 0
            && statvfs("/", &root) == 0 && (root.Flag & ReadOnlyFlag) != 0 && file.FileSystemId == root.FileSystemId;
    }

    /// <summary>
    /// Whether the file at <paramref name="path"/> cannot change or go away while the app runs (see
    /// <see cref="SystemFont.IsImmutable"/>): on the sealed system volume, or protected by System Integrity Protection
    /// on the system's data volume.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fonts macOS downloads as assets (PingFang, the CJK fallback, among them) live under <c>/System/Library/AssetsV2</c>,
    /// on the writable data volume, where they are marked restricted: no process may write them, root included, but
    /// the system's own. The system maps them itself: CoreText maps the fonts it opens, so the font daemon and every
    /// app showing Chinese text has PingFang mapped (as lsof lists), and writing such a file in place would crash
    /// them all; deleting a mapped file is safe (its pages stay until unmapped). So these files are as safe to map
    /// as the system volume's. Read instead, such a collection would be copied into the process a face at a time,
    /// its outlines included: 12 MB for each face of PingFang used.
    /// </para>
    /// <para>
    /// The flag counts only on the data volume of the running system: on another disk it protects nothing while
    /// that disk is ejected. With System Integrity Protection turned off, root could write these files, as it could
    /// change any other system file; the system is not meant to run that way, and an app cannot tell without private
    /// calls.
    /// </para>
    /// </remarks>
    internal static bool IsImmutable(string path) => IsOnSystemVolume(path) || IsSystemProtected(path);

    /// <summary>Whether the file is restricted by System Integrity Protection and on the running system's data volume.</summary>
    internal static bool IsSystemProtected(string path)
    {
        var request = new AttributeList { BitmapCount = 5, CommonAttributes = CommonFlagsAttribute };
        FlagsAttribute flags;
        if (getattrlist(path, &request, &flags, (nuint)sizeof(FlagsAttribute), 0) != 0 || (flags.Flags & RestrictedFlag) == 0) return false;
        Statvfs file, data;
        return statvfs(path, &file) == 0 && statvfs(DataVolume, &data) == 0 && file.FileSystemId == data.FileSystemId;
    }

    /// <summary>Describes each descriptor in <paramref name="array"/> (a <c>CFArray</c> the caller owned; released here).</summary>
    private static List<SystemFont> DescribeAll(nint array)
    {
        var fonts = new List<SystemFont>();
        if (array == 0) return fonts;
        try
        {
            var count = CFArrayGetCount(array);
            for (nint i = 0; i < count; i++)
            {
                if (Describe(CFArrayGetValueAtIndex(array, i)) is { } font) fonts.Add(font);
            }
        }
        finally
        {
            CFRelease(array);
        }
        return fonts;
    }

    private static SystemFont? Describe(nint descriptor)
    {
        var url = CoreText.CTFontDescriptorCopyAttribute(descriptor, CoreText.UrlAttribute);
        var path = FilePath(url);
        Release(url);
        if (path is null) return null;
        var postScriptName = CopyString(descriptor, CoreText.NameAttribute);
        if (string.IsNullOrEmpty(postScriptName)) return null;
        var familyName = CopyString(descriptor, CoreText.FamilyNameAttribute) ?? "";
        return new SystemFont(path, postScriptName, familyName, Variations(descriptor), IsImmutable(path));
    }

    private static string? CopyString(nint descriptor, nint attribute)
    {
        var value = CoreText.CTFontDescriptorCopyAttribute(descriptor, attribute);
        try
        {
            return ToManagedString(value);
        }
        finally
        {
            Release(value);
        }
    }

    /// <summary>The descriptor's axis values: a dictionary from tags (as 32-bit numbers) to user-space values.</summary>
    private static FontVariation[] Variations(nint descriptor)
    {
        var dictionary = CoreText.CTFontDescriptorCopyAttribute(descriptor, CoreText.VariationAttribute);
        if (dictionary == 0) return [];
        try
        {
            var count = (int)CFDictionaryGetCount(dictionary);
            if (count <= 0) return [];
            var keys = new nint[count];
            var values = new nint[count];
            fixed (nint* k = keys, v = values)
            {
                CFDictionaryGetKeysAndValues(dictionary, k, v);
            }
            var variations = new List<FontVariation>(count);
            for (var i = 0; i < count; i++)
            {
                if (TryGetInt64(keys[i], out var tag) && tag is > 0 and <= uint.MaxValue && TryGetDouble(values[i], out var value) && double.IsFinite(value))
                    variations.Add(new FontVariation(TagName((uint)tag), (float)value));
            }
            // Dictionary order is arbitrary: sort, so equal instances list equal variations.
            variations.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
            return [.. variations];
        }
        finally
        {
            CFRelease(dictionary);
        }
    }

    private static string TagName(uint tag) =>
        string.Create(4, tag, static (span, t) =>
        {
            for (var i = 0; i < 4; i++) span[i] = (char)((t >> (24 - (8 * i))) & 0xFF);
        });

    private static void Release(nint obj)
    {
        if (obj != 0) CFRelease(obj);
    }

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statvfs(string path, Statvfs* info);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getattrlist(string path, AttributeList* attributes, void* buffer, nuint bufferSize, uint options);

    /// <summary><c>struct attrlist</c>: which attributes <c>getattrlist</c> returns, the same on arm64 and x86-64.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttributes;
        public uint VolumeAttributes;
        public uint DirectoryAttributes;
        public uint FileAttributes;
        public uint ForkAttributes;
    }

    /// <summary>What <c>getattrlist</c> returns for <c>ATTR_CMN_FLAGS</c> alone: its length, then the file's flags.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FlagsAttribute
    {
        public uint Length;
        public uint Flags;
    }

    /// <summary><c>struct statvfs</c>, the same on arm64 and x86-64 (64 bytes, flags at offset 48).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Statvfs
    {
        public nuint BlockSize;
        public nuint FragmentSize;
        public uint Blocks;
        public uint FreeBlocks;
        public uint AvailableBlocks;
        public uint Files;
        public uint FreeFiles;
        public uint AvailableFiles;
        public nuint FileSystemId;
        public ulong Flag;
        public nuint MaxNameLength;
    }
}

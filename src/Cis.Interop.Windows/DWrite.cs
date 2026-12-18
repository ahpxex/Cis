using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The parts of DirectWrite the Windows backend lists installed fonts with: the system font set, each face's
/// properties, the file it is in, and a named instance's axis values. No font is opened through DirectWrite; the text
/// engine reads the files itself.
/// </summary>
/// <remarks>
/// <para>
/// The shared factory and the objects it gives are free-threaded: they may be used from any thread, with no COM
/// apartment.
/// </para>
/// <para>
/// Overloaded methods take their vtable slots in the reverse of their declaration order (the Microsoft compiler groups
/// overloads at the first one's place and lays them out backwards), so a header's text does not give their slots.
/// Those below follow the C vtables of mingw-w64's <c>dwrite_3.h</c>, which are written out in slot order, and were
/// checked by calling them.
/// </para>
/// </remarks>
internal static unsafe partial class DWrite
{
    /// <summary>The factory shared with every other DirectWrite user in the process (DWRITE_FACTORY_TYPE_SHARED).</summary>
    public const int FactoryTypeShared = 0;

    /// <summary>A factory of the interface <paramref name="iid"/>, which the caller owns.</summary>
    [LibraryImport("dwrite.dll")]
    public static partial int DWriteCreateFactory(int factoryType, Guid* iid, void** factory);

    /// <summary>The font's file is on this machine (DWRITE_LOCALITY_LOCAL); remote and partial ones are downloadable.</summary>
    public const int LocalityLocal = 2;

    // DWRITE_FONT_PROPERTY_ID: what a font set can be asked about, or filtered by.

    /// <summary>The family name of the weight-stretch-style model, the one GDI grouped faces under ("Segoe UI Semibold").</summary>
    public const int PropertyWeightStretchStyleFamilyName = 1;

    /// <summary>The typographic family name, which groups every weight and width ("Segoe UI"); absent when the font names none.</summary>
    public const int PropertyTypographicFamilyName = 2;

    /// <summary>The family name GDI knows the face by, which may be shortened (RBIZ family).</summary>
    public const int PropertyWin32FamilyName = 5;

    /// <summary>The face's PostScript name, or a named instance's.</summary>
    public const int PropertyPostScriptName = 6;

    /// <summary>The face's weight as a number (100 to 950), written out.</summary>
    public const int PropertyWeight = 10;

    /// <summary>The face's stretch as a number (1 to 9, 5 normal), written out.</summary>
    public const int PropertyStretch = 11;

    /// <summary>The face's style as a number (0 normal, 1 oblique, 2 italic), written out.</summary>
    public const int PropertyStyle = 12;

    /// <summary>The axis is a variation axis of a variable font, with a range of values (DWRITE_FONT_AXIS_ATTRIBUTES_VARIABLE).</summary>
    public const int AxisAttributeVariable = 0x0001;
}

/// <summary>A property a font set is filtered by (DWRITE_FONT_PROPERTY).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DWriteFontProperty
{
    public int PropertyId;
    public char* Value;

    /// <summary>The locale the value is in; empty matches the value in any locale.</summary>
    public char* LocaleName;
}

/// <summary>One axis of a variable font's instance (DWRITE_FONT_AXIS_VALUE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DWriteFontAxisValue
{
    /// <summary>The axis tag, its first letter in the low byte (DWRITE_MAKE_FONT_AXIS_TAG).</summary>
    public uint Tag;
    public float Value;
}

/// <summary>DirectWrite's factory at the level that has font sets (IDWriteFactory3, Windows 10 and later).</summary>
internal unsafe struct IDWriteFactory3
{
    public static Guid Iid => new(0x9a1b41c3, 0xd3bb, 0x466a, 0x87, 0xfc, 0xfe, 0x67, 0x55, 0x6a, 0x3b, 0x65);

    /// <summary>
    /// The installed fonts, the user's own included, as a font set the caller owns. Slot 35: IDWriteFactory's 21
    /// methods, IDWriteFactory1's 2, IDWriteFactory2's 5, then IDWriteFactory3's fifth.
    /// </summary>
    public int GetSystemFontSet(IDWriteFontSet** fontSet) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFactory3*, IDWriteFontSet**, int>)Com.Slot(ref this, 35))(Com.This(ref this), fontSet);
}

/// <summary>DirectWrite's factory at the level that reads a font's axes (IDWriteFactory6, Windows 10 1803 and later).</summary>
internal unsafe struct IDWriteFactory6
{
    public static Guid Iid => new(0xf3744d80, 0x21f7, 0x42eb, 0xb3, 0x5d, 0x99, 0x5b, 0xc7, 0x2f, 0xc2, 0x23);

    /// <summary>
    /// The face at <paramref name="faceIndex"/> of the file as a resource, which the caller owns: what it varies by.
    /// Slot 49: IDWriteFactory4's 3 methods and IDWriteFactory5's 5 follow IDWriteFactory3's, then IDWriteFactory6's second.
    /// </summary>
    public int CreateFontResource(IDWriteFontFile* file, uint faceIndex, IDWriteFontResource** resource) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFactory6*, IDWriteFontFile*, uint, IDWriteFontResource**, int>)Com.Slot(ref this, 49))(
            Com.This(ref this), file, faceIndex, resource);
}

/// <summary>A face of a font file and the axes it varies by (IDWriteFontResource).</summary>
internal unsafe struct IDWriteFontResource
{
    /// <summary>How many axes the face has: those of a variable font's <c>fvar</c> and the ones DirectWrite gives every face.</summary>
    public uint GetFontAxisCount() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontResource*, uint>)Com.Slot(ref this, 5))(Com.This(ref this));

    /// <summary>Each axis's tag and default value, in axis order.</summary>
    public int GetDefaultFontAxisValues(DWriteFontAxisValue* values, uint count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontResource*, DWriteFontAxisValue*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), values, count);

    /// <summary>What the axis at <paramref name="axis"/> is (DWRITE_FONT_AXIS_ATTRIBUTES): see <see cref="DWrite.AxisAttributeVariable"/>.</summary>
    public int GetFontAxisAttributes(uint axis) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontResource*, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), axis);
}

/// <summary>A list of font faces and their properties (IDWriteFontSet).</summary>
internal unsafe struct IDWriteFontSet
{
    public uint GetFontCount() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontSet*, uint>)Com.Slot(ref this, 3))(Com.This(ref this));

    /// <summary>The face at <paramref name="index"/>, which the caller owns.</summary>
    public int GetFontFaceReference(uint index, IDWriteFontFaceReference** reference) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontSet*, uint, IDWriteFontFaceReference**, int>)Com.Slot(ref this, 4))(Com.This(ref this), index, reference);

    /// <summary>
    /// A property of the face at <paramref name="index"/> in every locale it is given in, which the caller owns; null
    /// with <paramref name="exists"/> false when the face has none. The first of the three overloads, so the last slot.
    /// </summary>
    public int GetPropertyValues(uint index, int propertyId, int* exists, IDWriteLocalizedStrings** values) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontSet*, uint, int, int*, IDWriteLocalizedStrings**, int>)Com.Slot(ref this, 9))(
            Com.This(ref this), index, propertyId, exists, values);

    /// <summary>The faces that have every one of the properties, as a font set the caller owns. The first overload, so the second slot.</summary>
    public int GetMatchingFonts(DWriteFontProperty* properties, uint count, IDWriteFontSet** filtered) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontSet*, DWriteFontProperty*, uint, IDWriteFontSet**, int>)Com.Slot(ref this, 12))(
            Com.This(ref this), properties, count, filtered);
}

/// <summary>A string in several locales (IDWriteLocalizedStrings).</summary>
internal unsafe struct IDWriteLocalizedStrings
{
    public uint GetCount() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalizedStrings*, uint>)Com.Slot(ref this, 3))(Com.This(ref this));

    /// <summary>The index of the string in <paramref name="localeName"/> (compared without case), if there is one.</summary>
    public int FindLocaleName(char* localeName, uint* index, int* exists) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalizedStrings*, char*, uint*, int*, int>)Com.Slot(ref this, 4))(Com.This(ref this), localeName, index, exists);

    /// <summary>The length of the string at <paramref name="index"/>, without its terminating null.</summary>
    public int GetStringLength(uint index, uint* length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalizedStrings*, uint, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), index, length);

    /// <summary>Copies the string at <paramref name="index"/> and a terminating null into <paramref name="buffer"/>.</summary>
    public int GetString(uint index, char* buffer, uint size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalizedStrings*, uint, char*, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), index, buffer, size);
}

/// <summary>A face in a file, not yet opened (IDWriteFontFaceReference).</summary>
internal unsafe struct IDWriteFontFaceReference
{
    /// <summary>Which face of its file the face is: 0 except in a collection.</summary>
    public uint GetFontFaceIndex() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference*, uint>)Com.Slot(ref this, 6))(Com.This(ref this));

    /// <summary>The bold and oblique DirectWrite would make up for the face (DWRITE_FONT_SIMULATIONS); 0 for none.</summary>
    public int GetSimulations() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference*, int>)Com.Slot(ref this, 7))(Com.This(ref this));

    /// <summary>The file the face is in, which the caller owns.</summary>
    public int GetFontFile(IDWriteFontFile** file) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference*, IDWriteFontFile**, int>)Com.Slot(ref this, 8))(Com.This(ref this), file);

    /// <summary>Whether the file is all on this machine (DWRITE_LOCALITY): see <see cref="DWrite.LocalityLocal"/>.</summary>
    public int GetLocality() => ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference*, int>)Com.Slot(ref this, 12))(Com.This(ref this));
}

/// <summary>A face reference that knows its instance's axis values (IDWriteFontFaceReference1, Windows 10 1709 and later).</summary>
internal unsafe struct IDWriteFontFaceReference1
{
    public static Guid Iid => new(0xc081fe77, 0x2fd1, 0x41ac, 0xa5, 0xa3, 0x34, 0x98, 0x3c, 0x4b, 0xa6, 0x1a);

    /// <summary>
    /// How many axes the instance has values for: those of a variable font, and for every face the ones DirectWrite
    /// gives each (weight, width, slant, italic), so a static face has some too.
    /// </summary>
    public uint GetFontAxisValueCount() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference1*, uint>)Com.Slot(ref this, 18))(Com.This(ref this));

    public int GetFontAxisValues(DWriteFontAxisValue* values, uint count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFaceReference1*, DWriteFontAxisValue*, uint, int>)Com.Slot(ref this, 19))(Com.This(ref this), values, count);
}

/// <summary>A font file, known by a key its loader understands (IDWriteFontFile).</summary>
internal unsafe struct IDWriteFontFile
{
    /// <summary>The key, which stays valid while the file object is held.</summary>
    public int GetReferenceKey(void** key, uint* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFile*, void**, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), key, size);

    /// <summary>The loader that reads the file, which the caller owns.</summary>
    public int GetLoader(IUnknown** loader) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteFontFile*, IUnknown**, int>)Com.Slot(ref this, 4))(Com.This(ref this), loader);
}

/// <summary>The loader of files on disk, which turns a key into the file's path (IDWriteLocalFontFileLoader).</summary>
internal unsafe struct IDWriteLocalFontFileLoader
{
    public static Guid Iid => new(0xb2d9f3ec, 0xc9fe, 0x4a11, 0xa2, 0xec, 0xd8, 0x62, 0x08, 0xf7, 0xc0, 0xa2);

    /// <summary>The path's length, without its terminating null. Slot 4: IDWriteFontFileLoader's one method comes first.</summary>
    public int GetFilePathLengthFromKey(void* key, uint keySize, uint* length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalFontFileLoader*, void*, uint, uint*, int>)Com.Slot(ref this, 4))(Com.This(ref this), key, keySize, length);

    /// <summary>Copies the path and a terminating null into <paramref name="path"/>.</summary>
    public int GetFilePathFromKey(void* key, uint keySize, char* path, uint size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDWriteLocalFontFileLoader*, void*, uint, char*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), key, keySize, path, size);
}

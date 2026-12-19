using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The Spell Checking API (spellcheck.h, Windows 8 on; <c>ISpellChecker2</c> Windows 10 on) and the user's languages
/// the Windows Runtime gives (<c>Windows.System.UserProfile.GlobalizationPreferences</c>). The spell checker's objects
/// are free-threaded (its class is registered <c>ThreadingModel=Free</c> and they marshal themselves): they are made
/// and used on a thread in the multithreaded apartment.
/// </summary>
internal static unsafe partial class SpellChecking
{
    public static readonly Guid CLSID_SpellCheckerFactory = new(0x7AB36653, 0x1796, 0x484B, 0xBD, 0xFA, 0xE7, 0x4F, 0x1D, 0xB7, 0xC1, 0xDC);

    /// <summary>The runtime class whose statics are the user's globalization preferences.</summary>
    public const string GlobalizationPreferencesClass = "Windows.System.UserProfile.GlobalizationPreferences";

    /// <summary>The word is misspelled; the checker has suggestions (<c>CORRECTIVE_ACTION_GET_SUGGESTIONS</c>).</summary>
    public const int CORRECTIVE_ACTION_GET_SUGGESTIONS = 1;

    /// <summary>The word is misspelled and has one replacement (<c>CORRECTIVE_ACTION_REPLACE</c>).</summary>
    public const int CORRECTIVE_ACTION_REPLACE = 2;

    /// <summary>The word should go: a word repeated (<c>CORRECTIVE_ACTION_DELETE</c>), which is no misspelling.</summary>
    public const int CORRECTIVE_ACTION_DELETE = 3;

    /// <summary>Initializes COM on the calling thread, in the apartment <paramref name="flags"/> says.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(void* reserved, uint flags);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    /// <summary>The multithreaded apartment (<c>COINIT_MULTITHREADED</c>).</summary>
    public const uint COINIT_MULTITHREADED = 0;
}

/// <summary>Makes spell checkers and says which languages it has (<c>ISpellCheckerFactory</c>).</summary>
internal unsafe struct ISpellCheckerFactory
{
    public static readonly Guid IID = new(0x8E018A9D, 0x2415, 0x4677, 0xBF, 0x08, 0x79, 0x4E, 0xA6, 0x1F, 0x94, 0xBB);

    /// <summary>The languages it checks, as BCP 47 tags, which the caller owns.</summary>
    public int GetSupportedLanguages(IEnumString** languages) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellCheckerFactory*, IEnumString**, int>)Com.Slot(ref this, 3))(Com.This(ref this), languages);

    /// <summary>Whether it checks the language <paramref name="languageTag"/> (a BCP 47 tag).</summary>
    public int IsSupported(char* languageTag, int* supported) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellCheckerFactory*, char*, int*, int>)Com.Slot(ref this, 4))(Com.This(ref this), languageTag, supported);

    /// <summary>A checker of the language <paramref name="languageTag"/>, which the caller owns; E_INVALIDARG for a language it doesn't check.</summary>
    public int CreateSpellChecker(char* languageTag, ISpellChecker** checker) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellCheckerFactory*, char*, ISpellChecker**, int>)Com.Slot(ref this, 5))(Com.This(ref this), languageTag, checker);
}

/// <summary>
/// A spell checker of one language (<c>ISpellChecker</c>). It reads the user's dictionaries as it is made and follows
/// other checkers' changes to them a moment later, but not its own (see <c>WinSpellChecker</c>). Its ignored words are
/// its own.
/// </summary>
internal unsafe struct ISpellChecker
{
    public static readonly Guid IID = new(0xB6FD0B71, 0xE2BC, 0x4653, 0x8D, 0x05, 0xF1, 0x97, 0xE4, 0x12, 0x77, 0x0B);

    /// <summary>The errors of <paramref name="text"/> (not empty: E_INVALIDARG), which the caller owns.</summary>
    public int Check(char* text, IEnumSpellingError** errors) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellChecker*, char*, IEnumSpellingError**, int>)Com.Slot(ref this, 4))(Com.This(ref this), text, errors);

    /// <summary>What <paramref name="word"/> may be meant as, likeliest first, which the caller owns; S_FALSE if it is spelled right.</summary>
    public int Suggest(char* word, IEnumString** suggestions) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellChecker*, char*, IEnumString**, int>)Com.Slot(ref this, 5))(Com.This(ref this), word, suggestions);

    /// <summary>Adds <paramref name="word"/> to the user's dictionary of every language, and takes it off this language's excluded words.</summary>
    public int Add(char* word) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellChecker*, char*, int>)Com.Slot(ref this, 6))(Com.This(ref this), word);
}

/// <summary>A spell checker that can take words out of the user's dictionary again (<c>ISpellChecker2</c>).</summary>
internal unsafe struct ISpellChecker2
{
    public static readonly Guid IID = new(0xE7ED1C71, 0x87F7, 0x4378, 0xA8, 0x40, 0xC9, 0x20, 0x0D, 0xAC, 0xEE, 0x47);

    /// <summary>
    /// Takes <paramref name="word"/> out of the user's dictionary and puts it among this language's excluded words,
    /// which it marks even where the language's own dictionary has it.
    /// </summary>
    public int Remove(char* word) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellChecker2*, char*, int>)Com.Slot(ref this, 17))(Com.This(ref this), word);
}

/// <summary>The errors a check found, in order (<c>IEnumSpellingError</c>).</summary>
internal unsafe struct IEnumSpellingError
{
    /// <summary>The next error, which the caller owns; S_FALSE and null after the last.</summary>
    public int Next(ISpellingError** error) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IEnumSpellingError*, ISpellingError**, int>)Com.Slot(ref this, 3))(Com.This(ref this), error);
}

/// <summary>One error of a check (<c>ISpellingError</c>): where it is, in UTF-16 code units, and what to do about it.</summary>
internal unsafe struct ISpellingError
{
    public int GetStartIndex(uint* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellingError*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), value);

    public int GetLength(uint* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellingError*, uint*, int>)Com.Slot(ref this, 4))(Com.This(ref this), value);

    public int GetCorrectiveAction(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpellingError*, int*, int>)Com.Slot(ref this, 5))(Com.This(ref this), value);
}

/// <summary>Strings, one after another (<c>IEnumString</c>); each one the caller frees with <c>CoTaskMemFree</c>.</summary>
internal unsafe struct IEnumString
{
    /// <summary>Up to <paramref name="count"/> more strings into <paramref name="strings"/>; S_FALSE once fewer were left.</summary>
    public int Next(uint count, char** strings, uint* fetched) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IEnumString*, uint, char**, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), count, strings, fetched);
}

/// <summary>The user's globalization preferences (<c>IGlobalizationPreferencesStatics</c>).</summary>
internal unsafe struct IGlobalizationPreferencesStatics
{
    public static readonly Guid IID = new(0x01BF4326, 0xED37, 0x4E96, 0xB0, 0xE9, 0xC1, 0x34, 0x0D, 0x1E, 0xA1, 0x58);

    /// <summary>The user's languages, in their order of preference, as BCP 47 tags (<c>IVectorView&lt;HSTRING&gt;</c>), which the caller owns.</summary>
    public int GetLanguages(IVectorViewOfString** languages) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGlobalizationPreferencesStatics*, IVectorViewOfString**, int>)Com.Slot(ref this, 9))(Com.This(ref this), languages);
}

/// <summary>A read-only list of strings (<c>IVectorView&lt;HSTRING&gt;</c>).</summary>
internal unsafe struct IVectorViewOfString
{
    /// <summary>The string at <paramref name="index"/>, which the caller deletes.</summary>
    public int GetAt(uint index, nint* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVectorViewOfString*, uint, nint*, int>)Com.Slot(ref this, 6))(Com.This(ref this), index, value);

    public int GetSize(uint* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVectorViewOfString*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), size);
}

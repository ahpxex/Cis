using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// Enchant 2 (<c>libenchant-2.so.2</c>), the spelling library GNOME's and GTK's apps check with: a broker of the
/// spelling providers installed (Hunspell, Nuspell, Aspell, Voikko and others, ordered per language by
/// <c>enchant.ordering</c>), dictionaries of language tags ("en_US"), and the user's own words, which it keeps per
/// dictionary tag in its configuration folder (<c>$XDG_CONFIG_HOME/enchant/&lt;tag&gt;.dic</c>, the words added;
/// <c>&lt;tag&gt;.exc</c>, those excluded), shared with every app using it.
/// </summary>
/// <remarks>
/// <para>
/// The library is resolved on the first call (NativeAOT binds these imports lazily, so a published app links only the
/// C library); <see cref="TryLoad"/> answers false where Enchant isn't installed, before anything else here is called.
/// </para>
/// <para>
/// A broker and its dictionaries aren't safe to use from two threads at once: one thread uses them at a time. Strings
/// are UTF-8, a word given with its length in bytes. A dictionary is the broker's, let go of with
/// <see cref="enchant_broker_free_dict"/> before the broker is freed.
/// </para>
/// </remarks>
internal static unsafe partial class Enchant
{
    internal const string Library = "libenchant-2.so.2";

    private static readonly Lock s_lock = new();
    private static bool? s_loaded;

    /// <summary>Loads Enchant, once for the process; false where it isn't installed. Any thread.</summary>
    public static bool TryLoad()
    {
        lock (s_lock)
        {
            s_loaded ??= NativeLibrary.TryLoad(Library, out _);
            return s_loaded.Value;
        }
    }

    [LibraryImport(Library)]
    public static partial nint enchant_broker_init();

    [LibraryImport(Library)]
    public static partial void enchant_broker_free(nint broker);

    /// <summary>The dictionary of <paramref name="tag"/>, or of its language alone where there is none of the tag; 0 where neither is there.</summary>
    [LibraryImport(Library)]
    public static partial nint enchant_broker_request_dict(nint broker, byte* tag);

    [LibraryImport(Library)]
    public static partial void enchant_broker_free_dict(nint broker, nint dict);

    /// <summary>Whether there is a dictionary of <paramref name="tag"/>, or of its language alone.</summary>
    [LibraryImport(Library)]
    public static partial int enchant_broker_dict_exists(nint broker, byte* tag);

    /// <summary>
    /// Calls <paramref name="describe"/> once for each dictionary the providers have, with its language tag and its
    /// provider's name, description and file, strings valid only during the call.
    /// </summary>
    [LibraryImport(Library)]
    public static partial void enchant_broker_list_dicts(nint broker, delegate* unmanaged<byte*, byte*, byte*, byte*, void*, void> describe, void* userData);

    /// <summary>0 where <paramref name="word"/> is spelled right (in the dictionary or the user's added words), positive where not, negative on an error.</summary>
    [LibraryImport(Library)]
    public static partial int enchant_dict_check(nint dict, byte* word, nint length);

    /// <summary>What <paramref name="word"/> may be meant as, the likeliest first, <paramref name="count"/> of them; freed with <see cref="enchant_dict_free_string_list"/>. Null for none.</summary>
    [LibraryImport(Library)]
    public static partial byte** enchant_dict_suggest(nint dict, byte* word, nint length, nuint* count);

    [LibraryImport(Library)]
    public static partial void enchant_dict_free_string_list(nint dict, byte** list);

    /// <summary>Adds <paramref name="word"/> to the user's words of the dictionary's tag, and takes it off the tag's excluded words.</summary>
    [LibraryImport(Library)]
    public static partial void enchant_dict_add(nint dict, byte* word, nint length);

    /// <summary>Takes <paramref name="word"/> out of the user's words of the dictionary's tag, and adds it to the tag's excluded words.</summary>
    [LibraryImport(Library)]
    public static partial void enchant_dict_remove(nint dict, byte* word, nint length);

    /// <summary>Whether <paramref name="word"/> is among the user's words of the dictionary's tag (or this session's).</summary>
    [LibraryImport(Library)]
    public static partial int enchant_dict_is_added(nint dict, byte* word, nint length);

    /// <summary>
    /// Whether the code point <paramref name="character"/> may be in a word of the dictionary at
    /// <paramref name="position"/>: 0 its start, 1 within it, 2 its end. A word is matched by a character at 0, then
    /// those at 1 for as long as they are, then going back to the last one at 2.
    /// </summary>
    [LibraryImport(Library)]
    public static partial int enchant_dict_is_word_character(nint dict, uint character, nuint position);

    /// <summary>Calls <paramref name="describe"/> once with the dictionary's tag and provider.</summary>
    [LibraryImport(Library)]
    public static partial void enchant_dict_describe(nint dict, delegate* unmanaged<byte*, byte*, byte*, byte*, void*, void> describe, void* userData);
}

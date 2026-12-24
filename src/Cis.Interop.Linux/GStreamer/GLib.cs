using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>
/// What of GLib (<c>libglib-2.0.so.0</c>) and GObject (<c>libgobject-2.0.so.0</c>) GStreamer's C API hands back:
/// errors, lists, strings to free, and objects' properties, set and read through <c>GValue</c>s (never the variadic
/// <c>g_object_set</c>, whose calling convention a typed function pointer can't follow on every ABI).
/// </summary>
internal static unsafe partial class GLib
{
    internal const string Library = "libglib-2.0.so.0";
    internal const string GObjectLibrary = "libgobject-2.0.so.0";

    // The fundamental types (G_TYPE_MAKE_FUNDAMENTAL: the number shifted left by 2).
    public const nuint TypeBoolean = 5 << 2;
    public const nuint TypeInt = 6 << 2;
    public const nuint TypeUInt = 7 << 2;
    public const nuint TypeInt64 = 10 << 2;
    public const nuint TypeUInt64 = 11 << 2;
    public const nuint TypeDouble = 15 << 2;
    public const nuint TypeString = 16 << 2;

    [LibraryImport(Library)]
    public static partial void g_free(void* memory);

    [LibraryImport(Library)]
    public static partial void g_error_free(nint error);

    [LibraryImport(Library)]
    public static partial void g_list_free(List* list);

    [LibraryImport(GObjectLibrary)]
    public static partial GValue* g_value_init(GValue* value, nuint type);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_unset(GValue* value);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_set_boolean(GValue* value, int boolean);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_set_int(GValue* value, int number);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_set_double(GValue* value, double number);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_set_string(GValue* value, byte* text);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_value_set_object(GValue* value, nint instance);

    [LibraryImport(GObjectLibrary)]
    public static partial int g_value_get_int(GValue* value);

    /// <summary>The value's own text, which it frees.</summary>
    [LibraryImport(GObjectLibrary)]
    public static partial byte* g_value_get_string(GValue* value);

    [LibraryImport(GObjectLibrary)]
    public static partial double g_value_get_double(GValue* value);

    [LibraryImport(GObjectLibrary)]
    public static partial nint g_value_get_boxed(GValue* value);

    /// <summary>The <c>GValueArray</c> GType, the boxed list older elements (<c>level</c>) post.</summary>
    [LibraryImport(GObjectLibrary)]
    public static partial nuint g_value_array_get_type();

    [LibraryImport(GObjectLibrary)]
    public static partial GValue* g_value_array_get_nth(nint array, uint index);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_object_set_property(nint instance, byte* name, GValue* value);

    [LibraryImport(GObjectLibrary)]
    public static partial void g_object_get_property(nint instance, byte* name, GValue* value);

    /// <summary>A property's <c>GParamSpec</c> in <paramref name="objectClass"/> (an object's first field), or 0 where it has none so named.</summary>
    [LibraryImport(GObjectLibrary)]
    public static partial nint g_object_class_find_property(nint objectClass, byte* name);

    /// <summary>
    /// Calls <paramref name="handler"/> whenever the object emits the signal, with its arguments and then
    /// <paramref name="data"/>, for as long as the object lives; on whichever thread emits it.
    /// </summary>
    [LibraryImport(GObjectLibrary)]
    public static partial nuint g_signal_connect_data(nint instance, byte* signal, void* handler, nint data, nint destroyData, int flags);

    /// <summary>The number of the signal named among those of <paramref name="type"/>, or 0 where it has none.</summary>
    [LibraryImport(GObjectLibrary)]
    public static partial uint g_signal_lookup(byte* name, nuint type);

    /// <summary>Whether <paramref name="type"/> is <paramref name="ancestor"/> or derives from it.</summary>
    [LibraryImport(GObjectLibrary)]
    public static partial int g_type_is_a(nuint type, nuint ancestor);

    /// <summary>The GType of an object (<c>G_OBJECT_TYPE</c>): its class's first field.</summary>
    public static nuint TypeOf(nint instance) => **(nuint**)instance;

    /// <summary>Whether a GObject has a property named <paramref name="name"/>.</summary>
    public static bool HasProperty(nint instance, ReadOnlySpan<byte> name)
    {
        fixed (byte* property = name)
        {
            return g_object_class_find_property(*(nint*)instance, property) != 0;
        }
    }

    /// <summary>Sets a <c>gboolean</c> property of a GObject.</summary>
    public static void SetBoolean(nint instance, ReadOnlySpan<byte> name, bool value)
    {
        GValue v = default;
        g_value_init(&v, TypeBoolean);
        g_value_set_boolean(&v, value ? 1 : 0);
        Set(instance, name, &v);
    }

    /// <summary>Sets a <c>gint</c> property of a GObject.</summary>
    public static void SetInt(nint instance, ReadOnlySpan<byte> name, int value)
    {
        GValue v = default;
        g_value_init(&v, TypeInt);
        g_value_set_int(&v, value);
        Set(instance, name, &v);
    }

    /// <summary>Sets a <c>gdouble</c> property of a GObject.</summary>
    public static void SetDouble(nint instance, ReadOnlySpan<byte> name, double value)
    {
        GValue v = default;
        g_value_init(&v, TypeDouble);
        g_value_set_double(&v, value);
        Set(instance, name, &v);
    }

    /// <summary>Sets a string property of a GObject (copied).</summary>
    public static void SetString(nint instance, ReadOnlySpan<byte> name, string value)
    {
        GValue v = default;
        g_value_init(&v, TypeString);
        var bytes = Utf8Z(value);
        fixed (byte* text = bytes)
        {
            g_value_set_string(&v, text);
        }
        Set(instance, name, &v);
    }

    /// <summary>Sets an object property of a GObject to <paramref name="value"/> (which it takes a reference to).</summary>
    public static void SetObject(nint instance, ReadOnlySpan<byte> name, nint value)
    {
        GValue v = default;
        g_value_init(&v, TypeOf(value));
        g_value_set_object(&v, value);
        Set(instance, name, &v);
    }

    /// <summary>Reads a <c>gint</c> property of a GObject.</summary>
    public static int GetInt(nint instance, ReadOnlySpan<byte> name)
    {
        GValue v = default;
        g_value_init(&v, TypeInt);
        fixed (byte* property = name)
        {
            g_object_get_property(instance, property, &v);
        }
        var value = g_value_get_int(&v);
        g_value_unset(&v);
        return value;
    }

    /// <summary>Reads a string property of a GObject; null for none.</summary>
    public static string? GetString(nint instance, ReadOnlySpan<byte> name)
    {
        GValue v = default;
        g_value_init(&v, TypeString);
        fixed (byte* property = name)
        {
            g_object_get_property(instance, property, &v);
        }
        var value = Utf8(g_value_get_string(&v));
        g_value_unset(&v);
        return value;
    }

    private static void Set(nint instance, ReadOnlySpan<byte> name, GValue* value)
    {
        fixed (byte* property = name)
        {
            g_object_set_property(instance, property, value);
        }
        g_value_unset(value);
    }

    /// <summary>A <c>GError</c>'s message, the error freed; null for no error.</summary>
    public static string? TakeErrorMessage(nint error)
    {
        if (error == 0) return null;
        var message = Utf8(((Error*)error)->Message);
        g_error_free(error);
        return message;
    }

    /// <summary>An error's domain and code, freeing it; null for null.</summary>
    public static (uint Domain, int Code)? TakeErrorCode(nint error)
    {
        if (error == 0) return null;
        var told = (((Error*)error)->Domain, ((Error*)error)->Code);
        g_error_free(error);
        return told;
    }

    /// <summary>A UTF-8 string ending in a zero byte, or null.</summary>
    public static string? Utf8(byte* text) => text is null ? null : Marshal.PtrToStringUTF8((nint)text);

    /// <summary>A string GLib allocated, as UTF-8 text, freed; null for null.</summary>
    public static string? TakeUtf8(byte* text)
    {
        if (text is null) return null;
        var value = Utf8(text);
        g_free(text);
        return value;
    }

    /// <summary><paramref name="text"/> as UTF-8 with a zero byte after it.</summary>
    public static byte[] Utf8Z(string text)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }

    /// <summary><c>GError</c>: where an error comes from, its code, and its message.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Error
    {
        public uint Domain;
        public int Code;
        public byte* Message;
    }

    /// <summary><c>GList</c>: a doubly linked list's node.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct List
    {
        public nint Data;
        public List* Next;
        public List* Previous;
    }
}

/// <summary>
/// <c>GValue</c>: a value of any GType. Zeroed (<c>default</c>) before <see cref="GLib.g_value_init"/>, unset after.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GValue
{
    public nuint Type;
    public ulong Data0;
    public ulong Data1;
}

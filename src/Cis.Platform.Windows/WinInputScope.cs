using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.TextServices;

namespace Cis.Platform.Windows;

/// <summary>
/// What the text of a view's text store is (<c>ITfInputScope</c>), as the editable with focus says
/// (<see cref="TextInputOptions.Kind"/>): the value of its document's <c>GUID_PROP_INPUTSCOPE</c> attribute
/// (<see cref="WinTextStore"/>). An input method for Chinese or Japanese starts out typing letters as they are where it
/// is an email address, a web address or a number; the touch keyboard shows its @, .com or digits.
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class WinInputScope : ITfInputScope
{
    /// <summary>What the text is now; read each time the text services ask.</summary>
    public TextInputKind Kind { get; set; }

    /// <summary>The input scope (<c>IS_</c>) <paramref name="kind"/> is.</summary>
    internal static int ScopeOf(TextInputKind kind) => kind switch
    {
        TextInputKind.Password => IS_PASSWORD,
        TextInputKind.Email => IS_EMAIL_SMTPEMAILADDRESS,
        TextInputKind.Url => IS_URL,
        TextInputKind.Number => IS_NUMBER,
        TextInputKind.Telephone => IS_TELEPHONE_FULLTELEPHONENUMBER,
        TextInputKind.Search => IS_SEARCH,
        _ => IS_DEFAULT,
    };

    /// <summary>The one scope, in memory the caller frees (<c>CoTaskMemFree</c>), as the interface asks.</summary>
    public int GetInputScopes(int** scopes, uint* count)
    {
        if (scopes is null || count is null) return Ole32.E_INVALIDARG;
        var memory = (int*)Marshal.AllocCoTaskMem(sizeof(int));
        *memory = ScopeOf(Kind);
        *scopes = memory;
        *count = 1;
        return Ole32.NOERROR;
    }

    // No phrases, expression or grammar: what the text is says it all.
    public int GetPhrase(void*** phrases, uint* count) => Ole32.E_NOTIMPL;

    public int GetRegularExpression(void** expression) => Ole32.E_NOTIMPL;

    public int GetSRGS(void** srgs) => Ole32.E_NOTIMPL;

    public int GetXML(void** xml) => Ole32.E_NOTIMPL;
}

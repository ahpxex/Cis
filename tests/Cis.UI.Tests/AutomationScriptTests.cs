using Cis.UI.Automation;

namespace Cis.UI.Tests;

public class AutomationScriptTests
{
    private static string? NoVariables(string name) => null;

    [Fact]
    public void Words_split_as_a_shell_splits_them()
    {
        Assert.Equal(["click", "label=Save as", "role=Button"], AutomationScript.Words("click \"label=Save as\" role=Button", NoVariables));
        Assert.Equal(["type", "text=it's \"quoted\""], AutomationScript.Words("type \"text=it's \\\"quoted\\\"\"", NoVariables));
        Assert.Equal(["type", "text=a $ b"], AutomationScript.Words("type 'text=a $ b'  # a comment", NoVariables));
        Assert.Equal(["wait", "label=#1"], AutomationScript.Words("wait label=#1", NoVariables));
        Assert.Empty(AutomationScript.Words("   # only a comment", NoVariables));
        Assert.Throws<FormatException>(() => AutomationScript.Words("type \"text=open", NoVariables));
    }

    [Fact]
    public void Variables_are_replaced_outside_single_quotes_and_an_unknown_one_fails()
    {
        string? Variables(string name) => name == "OUT" ? "/tmp/shots" : null;
        Assert.Equal(["screenshot", "path=/tmp/shots/a.png"], AutomationScript.Words("screenshot path=${OUT}/a.png", Variables));
        Assert.Equal(["screenshot", "path=/tmp/shots/a b.png"], AutomationScript.Words("screenshot \"path=${OUT}/a b.png\"", Variables));
        Assert.Equal(["type", "text=${OUT}"], AutomationScript.Words("type 'text=${OUT}'", Variables));
        Assert.Equal(["type", "text=$5"], AutomationScript.Words("type text=$5", Variables));
        var unknown = Assert.Throws<FormatException>(() => AutomationScript.Words("screenshot path=${HOME2}/a.png", Variables));
        Assert.Contains("HOME2", unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Requests_send_numbers_and_booleans_as_such_and_dotted_names_as_objects()
    {
        Assert.Equal("""{"command":"drag","from":{"label":"Volume","role":"Slider"},"steps":4,"to":{"x":300,"y":80.5}}""",
            AutomationScript.Request(["drag", "from.label=Volume", "from.role=Slider", "to.x=300", "to.y=80.5", "steps=4"]));
        Assert.Equal("""{"command":"wait","gone":true,"label":"Loading"}""", AutomationScript.Request(["wait", "label=Loading", "gone=true"]));
        Assert.Equal("""{"command":"tree","window":1}""", AutomationScript.Request(["tree", "window=1"]));
        Assert.Equal("""{"command":"tree","window":"Settings"}""", AutomationScript.Request(["tree", "window=Settings"]));
        Assert.Equal("""{"command":"wait","label":"Volume","value":"40"}""", AutomationScript.Request(["wait", "label=Volume", "value=40"]));
        Assert.Equal("""{"command":"screenshot","label":"Name","pad":4,"path":"a.png","zoom":2}""",
            AutomationScript.Request(["screenshot", "path=a.png", "label=Name", "pad=4", "zoom=2"]));
        Assert.Equal("""{"command":"click","label":"Far","reveal":true}""", AutomationScript.Request(["click", "label=Far", "reveal=true"]));
        Assert.Equal("""{"command":"click","element":12}""", AutomationScript.Request(["click", "element=12"]));
        Assert.Equal("""{"command":"elements","depth":2,"windowId":3}""", AutomationScript.Request(["elements", "windowId=3", "depth=2"]));
        Assert.Throws<FormatException>(() => AutomationScript.Request(["click", "x=left"]));
        Assert.Throws<FormatException>(() => AutomationScript.Request(["wait", "label=A", "checked=yes"]));
        Assert.Throws<FormatException>(() => AutomationScript.Request(["click", "Save"]));
        Assert.Throws<FormatException>(() => AutomationScript.Request(["click", "label=A", "label=B"]));
        Assert.Throws<FormatException>(() => AutomationScript.Request(["drag", "from=A", "from.x=1"]));
    }

    [Fact]
    public void A_script_is_one_command_a_line_and_a_bad_line_is_named()
    {
        var steps = AutomationScript.Parse("# a walk\n\nclick label=Add\r\n  press key=Enter   # done\n", NoVariables);
        Assert.Equal([(3, "click label=Add"), (4, "press key=Enter")], steps.Select(s => (s.Line, s.ToString())));
        Assert.Equal("""{"command":"press","key":"Enter"}""", steps[1].Request);
        var bad = Assert.Throws<FormatException>(() => AutomationScript.Parse("windows\nclick x=one\n", NoVariables));
        Assert.StartsWith("line 2: ", bad.Message, StringComparison.Ordinal);
    }
}

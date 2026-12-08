using System.Text;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// How a key is routed while text input is active: what the input method does with it, then the handler, then the
/// editing commands of the key bindings, then the system. AppKit's callbacks are played by a script.
/// </summary>
public class TextInputRouterTests
{
    private sealed class Editable : ITextInputClient
    {
        public StringBuilder Text { get; } = new();
        public TextRange Selection { get; set; }
        public TextRange? Composition { get; set; }
        public List<TextInputCommand> Commands { get; } = [];
        public bool UseCommands { get; set; } = true;

        public int Length => Text.Length;

        public string GetText(TextRange range) => Text.ToString(range.Start, range.Length);

        public void SetSelection(TextRange selection) => Selection = selection;

        public void CommitText(string text, TextRange? replace = null)
        {
            var target = replace ?? Composition ?? Selection;
            Text.Remove(target.Start, target.Length).Insert(target.Start, text);
            Composition = null;
            Selection = TextRange.Caret(target.Start + text.Length);
        }

        public void SetComposition(string text, TextRange selection, TextRange? replace = null)
        {
            var target = replace ?? Composition ?? Selection;
            Text.Remove(target.Start, target.Length).Insert(target.Start, text);
            Composition = text.Length == 0 ? null : new TextRange(target.Start, target.Start + text.Length);
            Selection = new TextRange(target.Start + selection.Start, target.Start + selection.End);
        }

        public void FinishComposition() => Composition = null;

        public bool OnCommand(TextInputCommand command)
        {
            Commands.Add(command);
            return UseCommands;
        }

        public Rect GetBounds(TextRange range) => default;

        public Rect GetUnionBounds(TextRange range) => default;

        public Rect VisibleBounds => default;

        public int? GetOffsetAt(Point point) => null;
    }

    private sealed class Host : ITextInputHost
    {
        public ITextInputClient? Client { get; set; }
        public TextInputOptions Options { get; set; }
        public TextInputRouter Router { get; set; } = null!;
        /// <summary>What AppKit does with the key: calls the router back, and says whether it handled it.</summary>
        public Func<TextInputRouter, bool> Script { get; set; } = _ => false;
        public bool UseKeys { get; set; }
        public List<string> Log { get; } = [];
        public int Flushes { get; private set; }

        public bool Interpret(nint keyEvent) => Script(Router);

        public bool DeliverKey(nint keyEvent)
        {
            Log.Add("key");
            return UseKeys;
        }

        public void PassOn(nint keyEvent) => Log.Add("system");

        public void FlushTextInputChanges() => Flushes++;
    }

    private static (Host Host, Editable Editable, TextInputRouter Router) Open(TextInputOptions options = default)
    {
        var editable = new Editable();
        var host = new Host { Client = editable, Options = options };
        host.Router = new TextInputRouter(host);
        return (host, editable, host.Router);
    }

    private static readonly NSRange s_none = NSRange.Empty;

    [Fact]
    public void Text_the_input_method_types_or_composes_ends_the_key()
    {
        var (host, editable, router) = Open();
        host.Script = r =>
        {
            r.InsertText("a", s_none);
            return true;
        };
        router.KeyDown(0, delivered: false);
        host.Script = r =>
        {
            r.SetMarkedText("ni", new NSRange(2, 0), s_none);
            return true;
        };
        router.KeyDown(0, delivered: false);
        Assert.Equal("ani", editable.Text.ToString());
        Assert.Equal(new TextRange(1, 3), editable.Composition);
        // Choosing a candidate: the input method uses the key without a word to the client.
        host.Script = _ => true;
        router.KeyDown(0, delivered: false);
        Assert.Empty(host.Log);
        Assert.True(host.Flushes >= 3);
    }

    [Fact]
    public void A_key_the_input_method_leaves_goes_to_the_handler_then_as_commands_to_the_client_then_to_the_system()
    {
        var (host, editable, router) = Open();
        host.Script = r =>
        {
            r.DoCommand("moveWordLeftAndModifySelection:");
            return true;
        };
        router.KeyDown(0, delivered: false);
        Assert.Equal(["key"], host.Log);
        Assert.Equal([new TextInputCommand(TextCommandKind.MoveWordLeft, Extend: true)], editable.Commands);

        // The handler uses it: no command.
        host.UseKeys = true;
        router.KeyDown(0, delivered: false);
        Assert.Single(editable.Commands);

        // Unused by the client, or a key without a command (noop:), or without anything at all: on to the system.
        host.UseKeys = false;
        editable.UseCommands = false;
        router.KeyDown(0, delivered: false);
        host.Script = r =>
        {
            r.DoCommand("noop:");
            return true;
        };
        router.KeyDown(0, delivered: false);
        host.Script = _ => false;
        router.KeyDown(0, delivered: false);
        Assert.Equal(["key", "key", "key", "system", "key", "system", "key", "system"], host.Log);
    }

    [Fact]
    public void A_key_that_commits_and_moves_does_both_and_a_key_the_handler_had_is_not_given_again()
    {
        var (host, editable, router) = Open();
        host.Script = r =>
        {
            r.SetMarkedText("ni", new NSRange(2, 0), s_none);
            return true;
        };
        router.KeyDown(0, delivered: false);
        host.Script = r =>
        {
            r.InsertText("你", s_none);
            r.DoCommand("moveLeft:");
            return true;
        };
        router.KeyDown(0, delivered: true);
        Assert.Equal("你", editable.Text.ToString());
        Assert.Equal([TextCommandKind.MoveLeft], editable.Commands.Select(c => c.Kind));
        Assert.Empty(host.Log);
    }

    [Fact]
    public void A_key_handled_without_a_composition_or_a_word_to_the_client_stays_the_apps()
    {
        var (host, _, router) = Open();
        host.Script = _ => true;
        router.KeyDown(0, delivered: false);
        Assert.Equal(["key", "system"], host.Log);
    }

    [Fact]
    public void Keys_characters_are_not_text_and_options_shape_what_arrives()
    {
        var (host, editable, router) = Open();
        // F5's private character, and a control character, from key bindings without a command.
        host.Script = r =>
        {
            r.InsertText("", s_none);
            r.InsertText("\u0011", s_none);
            return false;
        };
        router.KeyDown(0, delivered: false);
        Assert.Equal(0, editable.Length);
        Assert.Equal(["key", "system"], host.Log);

        // A single-line editable gets line breaks as spaces; a read-only one gets no text at all.
        router.InsertText("a\nb", s_none);
        Assert.Equal("a b", editable.Text.ToString());
        host.Options = new TextInputOptions(IsReadOnly: true);
        router.InsertText("x", s_none);
        router.SetMarkedText("y", new NSRange(1, 0), s_none);
        Assert.Equal("a b", editable.Text.ToString());
        Assert.Null(editable.Composition);

        // Outside a key, commands apply at once; without a client, nothing does.
        router.DoCommand("selectAll:");
        Assert.Equal([TextCommandKind.SelectAll], editable.Commands.Select(c => c.Kind));
        host.Client = null;
        router.InsertText("z", s_none);
        Assert.False(router.Perform(new TextInputCommand(TextCommandKind.Copy)));
    }

    [Fact]
    public void Replacement_ranges_stay_within_the_text_and_not_found_means_none()
    {
        var (_, editable, router) = Open();
        router.InsertText("hello", s_none);
        router.InsertText("J", new NSRange(0, 1));
        Assert.Equal("Jello", editable.Text.ToString());
        // A range running past the end is cut at it.
        router.InsertText("y", new NSRange(4, 99));
        Assert.Equal("Jelly", editable.Text.ToString());
        Assert.Null(TextInputRouter.ToTextRange(NSRange.Empty, 5));
        Assert.Equal(new TextRange(5, 5), TextInputRouter.ToTextRange(new NSRange(9, 2), 5));
        Assert.Equal(new TextRange(2, 5), TextInputRouter.ToTextRange(new NSRange(2, nuint.MaxValue), 5));
        Assert.True(TextInputRouter.ToNSRange(null).IsNotFound);
        var range = TextInputRouter.ToNSRange(new TextRange(1, 3));
        Assert.Equal(((nuint)1, (nuint)2), (range.Location, range.Length));
    }

    [Fact]
    public void Changes_to_tell_the_input_method_wait_until_the_router_is_done()
    {
        var (host, editable, router) = Open();
        var busyWhileCommitting = false;
        host.Script = r =>
        {
            busyWhileCommitting = r.IsBusy;
            r.InsertText("a", s_none);
            return true;
        };
        router.KeyDown(0, delivered: false);
        Assert.True(busyWhileCommitting);
        Assert.False(router.IsBusy);
        // Once for the key, after the input method returned; the commit inside it didn't flush.
        Assert.Equal(1, host.Flushes);
        Assert.Equal("a", editable.Text.ToString());
    }

    [Fact]
    public void Key_binding_selectors_name_the_platforms_commands()
    {
        Assert.Equal(new TextInputCommand(TextCommandKind.MoveLeft), TextInputSelectors.Command("moveLeft:"));
        Assert.Equal(new TextInputCommand(TextCommandKind.MoveDocumentEnd, Extend: true), TextInputSelectors.Command("moveToEndOfDocumentAndModifySelection:"));
        Assert.Equal(new TextInputCommand(TextCommandKind.MoveParagraphStart, Extend: true), TextInputSelectors.Command("moveParagraphBackwardAndModifySelection:"));
        Assert.Equal(new TextInputCommand(TextCommandKind.DeleteToParagraphEnd), TextInputSelectors.Command("deleteToEndOfParagraph:"));
        Assert.Equal(new TextInputCommand(TextCommandKind.Cancel), TextInputSelectors.Command("cancelOperation:"));
        Assert.Null(TextInputSelectors.Command("noop:"));
        Assert.Null(TextInputSelectors.Command("complete:"));
        // Every command is some selector's, and every movement extends with its "AndModifySelection" one.
        var commands = TextInputSelectors.All.Select(pair => pair.Value).ToList();
        Assert.Equal(Enum.GetValues<TextCommandKind>().Order(), commands.Select(c => c.Kind).Distinct().Order());
        Assert.All(commands.Where(c => c.IsMovement).Select(c => c.Kind).Distinct(),
            kind => Assert.Contains(new TextInputCommand(kind, Extend: true), commands));

        // The Edit menu: a read-only editable selects and copies; a password is never copied or cut.
        var readOnly = new TextInputOptions(IsReadOnly: true);
        var password = new TextInputOptions(TextInputKind.Password);
        Assert.True(TextInputSelectors.Allows(TextCommandKind.Copy, readOnly));
        Assert.False(TextInputSelectors.Allows(TextCommandKind.Paste, readOnly));
        Assert.False(TextInputSelectors.Allows(TextCommandKind.Copy, password));
        Assert.True(TextInputSelectors.Allows(TextCommandKind.Paste, password));
    }
}

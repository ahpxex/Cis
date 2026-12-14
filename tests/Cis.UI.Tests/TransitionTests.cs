using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// <c>Show</c> and <c>Switch</c> with a <see cref="Transition"/>: what comes fades in, what goes fades out inert before
/// it is disposed, and the first build comes as it is.
/// </summary>
public class TransitionTests
{
    // Six refresh intervals, so each frame moves a sixth of the way.
    private static readonly Transition s_fade = Transition.Fade(TimeSpan.FromSeconds(6.0 / 60), Easing.Linear);

    private static void Step(UIHarness ui)
    {
        ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
        ui.Platform.RenderFrames();
    }

    private static UIHarness Open(Content content, HeadlessOptions? options = null) =>
        new(Window("Transitions", size: new Size(200, 120), content: () => StackPanel(content: content)), options);

    [Fact]
    public void What_comes_fades_in_and_what_goes_fades_out_inert_then_is_disposed()
    {
        var signedIn = new Signal<bool>(true);
        var cleanups = 0;
        Button? signOut = null;
        Label? signedOut = null;
        using var ui = Open(() => Show(() => signedIn.Value,
            then: () =>
            {
                OnCleanup(() => cleanups++);
                signOut = Button("Sign out", height: 40);
            },
            otherwise: () => signedOut = Label("Signed out"),
            transition: s_fade));
        ui.Frames();
        // The first build comes as it is.
        Assert.Equal(1, signOut!.ComposedOpacity);
        Assert.True(ui.Driver.Has("Sign out", AccessibilityRole.Button));
        Assert.True(signOut.Focus());

        signedIn.Value = false;
        var stack = (StackPanel)ui.Window.Content!;
        // What comes is built at once, ahead of what goes, and can be used; what goes keeps its place, inert.
        Assert.NotNull(signedOut);
        Assert.Equal<Element>([signedOut, signOut], stack.Children.ToArray());
        Assert.Equal(0, signedOut.ComposedOpacity);
        Assert.True(signOut.IsInert);
        Assert.Null(ui.Window.FocusedElement);
        Assert.False(signOut.Focus());
        Step(ui);
        Assert.Equal(1 / 6f, signedOut.ComposedOpacity, 1e-4f);
        Assert.Equal(5 / 6f, signOut.ComposedOpacity, 1e-4f);
        Assert.False(ui.Driver.Has("Sign out"));
        Assert.True(ui.Driver.Has("Signed out"));
        var center = signOut.BoundsInWindow.Center;
        Assert.NotSame(signOut, ui.Window.HitTest(center));
        Assert.Equal(0, cleanups);

        for (var i = 0; i < 5; i++) Step(ui);
        Assert.Equal(1, signedOut.ComposedOpacity);
        Assert.True(signOut.IsDisposed);
        Assert.Equal(1, cleanups);
        Assert.Equal<Element>([signedOut], stack.Children.ToArray());
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
    }

    [Fact]
    public void Changing_again_part_way_builds_afresh_and_what_was_coming_fades_out_from_where_it_got()
    {
        var shown = new Signal<bool>(false);
        var built = new List<Label>();
        using var ui = Open(() => Show(() => shown.Value, then: () => built.Add(Label("Details")), transition: s_fade));
        ui.Frames();
        Assert.Empty(built);

        shown.Value = true;
        Step(ui);
        Step(ui);
        var first = built.Single();
        Assert.Equal(2 / 6f, first.ComposedOpacity, 1e-4f);

        shown.Value = false;
        Step(ui);
        Assert.True(first.IsInert);
        Assert.Equal(2 / 6f - ((2 / 6f) / 6), first.ComposedOpacity, 1e-4f);
        shown.Value = true;
        var second = built[1];
        Assert.NotSame(first, second);
        Assert.False(second.IsInert);
        ui.Session.Settle();
        Assert.True(first.IsDisposed);
        Assert.Equal(1, second.ComposedOpacity);
        Assert.Equal<Element>([second], ((StackPanel)ui.Window.Content!).Children.ToArray());
    }

    [Fact]
    public void A_branch_fading_out_of_nothing_goes_at_once_and_the_app_opacity_stays_its_own()
    {
        var shown = new Signal<bool>(true);
        Label? label = null;
        using var ui = Open(() => Show(() => shown.Value, then: () => label = Label("Half", opacity: 0.5f), transition: s_fade));
        ui.Frames();
        Assert.Equal(0.5f, label!.Opacity);
        shown.Value = false;
        Step(ui);
        Step(ui);
        Step(ui);
        // The app's own opacity is untouched; the transition's is on top of it.
        Assert.Equal(0.5f, label.Opacity);
        Assert.Equal(0.25f, label.ComposedOpacity, 1e-4f);

        shown.Value = true;
        var back = (Label)((StackPanel)ui.Window.Content!).GetChild(0);
        shown.Value = false;
        // Built and gone before any frame: it was at nothing, so it goes at once.
        Assert.True(back.IsDisposed);
        ui.Session.Settle();
        Assert.True(label.IsDisposed);
    }

    [Fact]
    public void Switch_fades_between_what_it_builds_for_each_value_and_more_built_in_a_branch_fades_with_it()
    {
        var page = new Signal<int>(0);
        var extra = new Signal<bool>(false);
        var pages = new Dictionary<int, Label>();
        Label? late = null;
        using var ui = Open(() => Switch(() => page.Value, value =>
        {
            pages[value] = Label($"Page {value}");
            Show(() => extra.Value, then: () => late = Label("More"));
        }, transition: s_fade));
        ui.Frames();
        page.Value = 1;
        Step(ui);
        // Built in the coming branch later, by a Show of its own, it fades with the branch.
        extra.Value = true;
        ui.Platform.RenderFrames();
        Assert.Equal(pages[1].ComposedOpacity, late!.ComposedOpacity);
        Assert.Equal(1 / 6f, late.ComposedOpacity, 1e-4f);
        ui.Session.Settle();
        Assert.True(pages[0].IsDisposed);
        Assert.Equal(1, late.ComposedOpacity);
        Assert.Equal(1, pages[1].ComposedOpacity);
    }

    [Fact]
    public void A_fade_stays_while_the_user_asks_for_less_motion()
    {
        var shown = new Signal<bool>(false);
        Label? label = null;
        using var ui = Open(() => Show(() => shown.Value, then: () => label = Label("Hello"), transition: s_fade), new HeadlessOptions { ReducesMotion = true });
        ui.Frames();
        shown.Value = true;
        Step(ui);
        Assert.Equal(1 / 6f, label!.ComposedOpacity, 1e-4f);
    }

    [Fact]
    public void The_block_going_part_way_takes_its_branches_and_their_fades_with_it()
    {
        var outer = new Signal<bool>(true);
        var inner = new Signal<bool>(true);
        var cleanups = 0;
        using var ui = Open(() => Show(() => outer.Value, then: () =>
            Show(() => inner.Value, then: () =>
            {
                OnCleanup(() => cleanups++);
                Label("Inner");
            }, otherwise: () => Label("Other"), transition: s_fade)));
        ui.Frames();
        inner.Value = false;
        Step(ui);
        outer.Value = false;
        ui.Frames();
        Assert.Equal(1, cleanups);
        Assert.Equal(0, ((StackPanel)ui.Window.Content!).ChildCount);
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
    }

    [Fact]
    public void A_modal_on_its_way_out_lets_go_of_the_keyboard()
    {
        var open = new Signal<bool>(true);
        Button? behind = null;
        Button? inside = null;
        using var ui = Open(() =>
        {
            behind = Button("Behind");
            Show(() => open.Value, then: () => StackPanel(modal: true, content: () => inside = Button("Inside")), transition: s_fade);
        });
        ui.Frames();
        Assert.True(inside!.Focus());
        Assert.False(behind!.Focus());

        open.Value = false;
        ui.Platform.RenderFrames();
        // Fading out, it is no longer what the keyboard is kept in: what is behind it can be used again.
        Assert.True(behind.Focus());
        Assert.True(ui.Driver.Has("Behind", AccessibilityRole.Button));
        ui.Session.Settle();
    }

    [Fact]
    public void In_a_panel_laying_its_children_over_each_other_two_views_cross_fade_in_one_place()
    {
        var page = new Signal<int>(0);
        Label? first = null;
        Label? second = null;
        // Every frame's layout is audited (the harness's default): both pages fit the box while they show together.
        using var ui = new UIHarness(Window("Pages", size: new Size(200, 120), content: () =>
            Box(height: 40, content: () => Switch(() => page.Value, value =>
            {
                if (value == 0) first = Label("First page");
                else second = Label("Second page");
            }, s_fade))));
        ui.Frames();
        page.Value = 1;
        Step(ui);
        Assert.NotNull(second);
        Assert.Equal(first!.BoundsInWindow.Position, second.BoundsInWindow.Position);
        Assert.Equal(1 / 6f, second.ComposedOpacity, 1e-4f);
        Assert.Equal(5 / 6f, first.ComposedOpacity, 1e-4f);
        ui.Settle();
        Assert.True(first.IsDisposed);
        Assert.Equal(1, second.ComposedOpacity);
    }

    [Fact]
    public void Fading_allocates_nothing_per_frame()
    {
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Fading", size: new Size(200, 120), content: () =>
            Box(content: () => Show(() => shown.Value, () => Label("Here"), () => Label("Gone"),
                Transition.Fade(TimeSpan.FromSeconds(1), Easing.Linear)))), checkFrames: false);
        ui.Frames();
        void Frames()
        {
            for (var i = 0; i < 2; i++) Step(ui);
        }
        shown.Value = false;
        Frames();
        Allocations.SkipUnlessOptimized();
        shown.Value = true;
        Step(ui);
        Assert.Equal(0, Allocations.Measure(Frames));
    }
}

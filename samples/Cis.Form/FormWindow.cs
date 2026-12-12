using Cis.Graphics;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Form;

/// <summary>
/// The window: the form in a column, each field with its caption and, once it shows, what is wrong with it beneath;
/// sending it takes the keyboard to the first field that is wrong, or shows the account made.
/// </summary>
public static class FormWindow
{
    private static readonly string[] s_strength = ["", "Weak", "Fair", "Good", "Strong"];

    public static Window Create(SignUpForm form) =>
        Window("Create Account", size: new Size(480, 720), content: () =>
            ScrollView(content: () =>
                // At most this wide, centered in a wider window (a stretched box with a limit is centered).
                Box(maxWidth: 440, padding: new Thickness(28, 32), content: () =>
                    Switch(() => form.Sent.Value, sent =>
                    {
                        if (sent) Done(form);
                        else Fields(form);
                    }))));

    private static void Fields(SignUpForm form)
    {
        // Where the keyboard is, by field: sending the form with something wrong moves it to the first such field.
        var focus = new Signal<Field?>(null);
        void Submit()
        {
            if (form.Submit() is { } wrong) focus.Value = wrong;
        }

        StackPanel(spacing: 18, content: () =>
        {
            StackPanel(spacing: 4, content: () =>
            {
                Label("Create your account", fontSize: 26, fontWeight: 700);
                Label("It takes a minute. Everything here can be changed later.", foreground: Themed(t => t.SecondaryForeground), wrapping: TextWrapping.Wrap);
            });

            FieldRow(form, Field.Name, "Name", () =>
                TextBox(form.Name, placeholder: "Ada Lovelace", invalid: Invalid(form, Field.Name), onSubmit: Submit,
                    focused: focus.Is(Field.Name), onLostFocus: () => form.Leave(Field.Name), accessibilityLabel: "Name", autoFocus: true));
            FieldRow(form, Field.Email, "Email", () =>
                TextBox(form.Email, placeholder: "ada@example.com", invalid: Invalid(form, Field.Email), onSubmit: Submit,
                    focused: focus.Is(Field.Email), onLostFocus: () => form.Leave(Field.Email), accessibilityLabel: "Email"));
            FieldRow(form, Field.Password, "Password", () =>
            {
                TextBox(form.Password, password: true, invalid: Invalid(form, Field.Password), onSubmit: Submit,
                    focused: focus.Is(Field.Password), onLostFocus: () => form.Leave(Field.Password), accessibilityLabel: "Password");
                // How strong it is, as the user types.
                Flex(spacing: 10, alignItems: Alignment.Center, visible: Bind(() => form.Password.Value.Length > 0), content: () =>
                {
                    ProgressBar(value: Bind(() => form.PasswordStrength() / 4.0), grow: 1, accessibilityLabel: "Password strength",
                        valueText: v => s_strength[(int)Math.Round(v * 4)]);
                    Label(() => s_strength[form.PasswordStrength()], fontSize: 12, foreground: Themed(t => t.SecondaryForeground), width: 48);
                });
            });
            FieldRow(form, Field.Confirm, "Confirm Password", () =>
                TextBox(form.Confirm, password: true, invalid: Invalid(form, Field.Confirm), onSubmit: Submit,
                    focused: focus.Is(Field.Confirm), onLostFocus: () => form.Leave(Field.Confirm), accessibilityLabel: "Confirm Password"));
            FieldRow(form, Field.Country, "Country", () =>
                ComboBox(form.Country, SignUpForm.Countries, placeholder: "Choose a country", invalid: Invalid(form, Field.Country), horizontalAlignment: Alignment.Start,
                    focused: focus.Is(Field.Country), onLostFocus: () => form.Leave(Field.Country), accessibilityLabel: "Country"));

            StackPanel(spacing: 8, content: () =>
            {
                Label("Plan", fontWeight: 600);
                PlanChoice(form, Plan.Free, "Free", "One project, community support.");
                PlanChoice(form, Plan.Pro, "Pro", "Unlimited projects and priority support.");
                PlanChoice(form, Plan.Team, "Team", "Everything in Pro, shared with your team.");
            });

            StackPanel(spacing: 8, content: () =>
            {
                CheckBox(form.Newsletter, text: "Send me the monthly newsletter");
                CheckBox(form.AcceptTerms, text: "I accept the terms of service", focused: focus.Is(Field.Terms),
                    onLostFocus: () => form.Leave(Field.Terms));
                Error(form, Field.Terms);
            });

            Button("Create Account", style: ButtonStyle.Accent, onClick: Submit, horizontalAlignment: Alignment.Stretch);
        });
    }

    /// <summary>A field: its caption, its control, and what is wrong with it once that shows.</summary>
    private static void FieldRow(SignUpForm form, Field field, string caption, Content control) =>
        StackPanel(spacing: 6, content: () =>
        {
            Label(caption, fontWeight: 600);
            control();
            Error(form, field);
        });

    /// <summary>What is wrong with <paramref name="field"/>, in the theme's error color, once it shows.</summary>
    private static void Error(SignUpForm form, Field field) =>
        Show(() => form.ShownError(field) is not null, () =>
            Label(() => form.ShownError(field) ?? "", fontSize: 12, foreground: Themed(t => t.Error), wrapping: TextWrapping.Wrap));

    private static Prop<bool> Invalid(SignUpForm form, Field field) => Bind(() => form.ShownError(field) is not null);

    private static void PlanChoice(SignUpForm form, Plan plan, string name, string description) =>
        Flex(spacing: 8, alignItems: Alignment.Start, content: () =>
        {
            RadioButton(form.Plan, plan, text: name, width: 72);
            Label(description, foreground: Themed(t => t.SecondaryForeground), wrapping: TextWrapping.Wrap, shrink: 1, minWidth: 0);
        });

    /// <summary>The account made: who it is for and what was chosen, and a way to make another.</summary>
    private static void Done(SignUpForm form) =>
        StackPanel(spacing: 18, content: () =>
        {
            Tick();
            // What was sent, read once: the form doesn't change while this shows.
            StackPanel(spacing: 6, content: () =>
            {
                Label($"Welcome, {form.Name.Peek().Trim()}!", fontSize: 26, fontWeight: 700, wrapping: TextWrapping.Wrap);
                Label("Your account is ready.", foreground: Themed(t => t.SecondaryForeground), wrapping: TextWrapping.Wrap);
            });
            Box(background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, cornerRadius: 10,
                padding: new Thickness(16, 14), content: () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Detail("Email", form.Email.Peek().Trim());
                    Detail("Country", form.Country.Peek());
                    Detail("Plan", form.Plan.Peek().ToString());
                    Detail("Newsletter", form.Newsletter.Peek() ? "Monthly" : "Off");
                }));
            Button("Create Another Account", onClick: form.Reset, horizontalAlignment: Alignment.Start, autoFocus: true);
        });

    /// <summary>One thing chosen, its name in a column of its own.</summary>
    private static void Detail(string name, string value) =>
        Flex(spacing: 12, content: () =>
        {
            Label(name, width: 96, foreground: Themed(t => t.SecondaryForeground));
            Label(value, wrapping: TextWrapping.Wrap, shrink: 1, minWidth: 0);
        });

    private static readonly Graphics.Path s_tick = new PathBuilder().MoveTo(17, 29).LineTo(24.5f, 36.5f).LineTo(39, 21).Build();

    /// <summary>A white tick on an accent disc: done.</summary>
    private static void Tick()
    {
        Paint? paint = null;
        paint = Paint((context, _) => context.StrokePath(s_tick, new StrokeStyle(4, LineCap.Round, LineJoin.Round), paint!.InheritedForeground),
            width: 56, height: 56, cornerRadius: 28, background: Themed(t => t.Accent), foreground: Themed(t => t.AccentForeground),
            horizontalAlignment: Alignment.Start, accessibilityHidden: true);
    }
}

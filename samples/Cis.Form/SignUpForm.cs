using Cis.Reactive;

namespace Cis.Form;

/// <summary>The fields of the form that can be wrong, in the order they show.</summary>
public enum Field
{
    Name,
    Email,
    Password,
    Confirm,
    Country,
    Terms,
}

/// <summary>The plans to sign up for.</summary>
public enum Plan
{
    Free,
    Pro,
    Team,
}

/// <summary>
/// A sign-up form: each field is a signal the window binds both ways, what is wrong with each is worked out from them
/// as they change, and a field's error shows once the user has left it, or tried to send the form. Nothing here knows
/// of the window, so it is tested on its own.
/// </summary>
public sealed class SignUpForm
{
    /// <summary>The fewest characters a password may have.</summary>
    public const int MinPasswordLength = 8;

    /// <summary>The countries to choose from.</summary>
    public static readonly string[] Countries =
        ["Australia", "Brazil", "Canada", "China", "France", "Germany", "India", "Japan", "Kenya", "Mexico", "Spain", "United Kingdom", "United States"];

    private readonly Signal<bool>[] _left = [new(false), new(false), new(false), new(false), new(false), new(false)];

    public Signal<string> Name { get; } = new("");

    public Signal<string> Email { get; } = new("");

    public Signal<string> Password { get; } = new("");

    public Signal<string> Confirm { get; } = new("");

    /// <summary>The country chosen; empty for none yet.</summary>
    public Signal<string> Country { get; } = new("");

    public Signal<Plan> Plan { get; } = new(Form.Plan.Free);

    public Signal<bool> Newsletter { get; } = new(false);

    public Signal<bool> AcceptTerms { get; } = new(false);

    /// <summary>Whether the user tried to send the form: every field's error shows from then on.</summary>
    public Signal<bool> Tried { get; } = new(false);

    /// <summary>Whether the form was sent, all of it right.</summary>
    public Signal<bool> Sent { get; } = new(false);

    /// <summary>The user left <paramref name="field"/> (it lost focus): its error, if any, shows from now on.</summary>
    public void Leave(Field field) => _left[(int)field].Value = true;

    /// <summary>What is wrong with <paramref name="field"/>, whether or not it shows yet; null for nothing. Reading it tracks the field.</summary>
    public string? ErrorOf(Field field) => field switch
    {
        Field.Name => Name.Value.Trim().Length == 0 ? "Enter your name." : null,
        Field.Email => Email.Value.Trim() is var email && email.Length == 0 ? "Enter your email address."
            : !LooksLikeEmail(email) ? "That doesn't look like an email address." : null,
        Field.Password => Password.Value.Length < MinPasswordLength ? $"Use at least {MinPasswordLength} characters." : null,
        Field.Confirm => Confirm.Value != Password.Value ? "The passwords don't match." : null,
        Field.Country => Country.Value.Length == 0 ? "Choose your country." : null,
        Field.Terms => AcceptTerms.Value ? null : "Accept the terms to create the account.",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>
    /// What is wrong with <paramref name="field"/> as the window shows it: only once the user left the field or tried
    /// to send the form. Reading it tracks what it depends on.
    /// </summary>
    public string? ShownError(Field field) => _left[(int)field].Value || Tried.Value ? ErrorOf(field) : null;

    /// <summary>How strong the password is, from 0 (none) to 4: long enough, longer still, mixed case, digits and symbols.</summary>
    public int PasswordStrength()
    {
        var password = Password.Value;
        if (password.Length == 0) return 0;
        var strength = password.Length >= MinPasswordLength ? 1 : 0;
        if (password.Length >= 12) strength++;
        if (password.Any(char.IsUpper) && password.Any(char.IsLower)) strength++;
        if (password.Any(char.IsDigit) && password.Any(c => !char.IsLetterOrDigit(c))) strength++;
        return strength;
    }

    /// <summary>
    /// Tries to send the form: if anything is wrong, every error shows and the first field that is wrong is returned,
    /// for the window to take the user to; else the form is sent and null is returned.
    /// </summary>
    public Field? Submit()
    {
        Tried.Value = true;
        foreach (var field in Enum.GetValues<Field>())
        {
            if (Reactive.Reactive.Untracked(() => ErrorOf(field)) is not null) return field;
        }
        Sent.Value = true;
        return null;
    }

    /// <summary>Empties the form, to sign up someone else.</summary>
    public void Reset() => Reactive.Reactive.Batch(this, static form =>
    {
        form.Name.Value = form.Email.Value = form.Password.Value = form.Confirm.Value = form.Country.Value = "";
        form.Plan.Value = Form.Plan.Free;
        form.Newsletter.Value = form.AcceptTerms.Value = false;
        foreach (var left in form._left) left.Value = false;
        form.Tried.Value = form.Sent.Value = false;
    });

    /// <summary>
    /// Whether <paramref name="email"/> could be an address: one @ with something before it, and after it a domain of
    /// dot-separated parts with no spaces. The server that sends to it is the real check.
    /// </summary>
    public static bool LooksLikeEmail(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != email.LastIndexOf('@') || email.Any(char.IsWhiteSpace)) return false;
        var domain = email[(at + 1)..];
        var parts = domain.Split('.');
        return parts.Length >= 2 && parts.All(part => part.Length > 0);
    }
}

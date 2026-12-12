namespace Cis.Form.Tests;

/// <summary>The form's model on its own: what is wrong with each field, when it shows, the password's strength, sending and starting over.</summary>
public sealed class SignUpFormTests
{
    private static SignUpForm Filled() => new()
    {
        Name = { Value = "Ada Lovelace" },
        Email = { Value = "ada@example.com" },
        Password = { Value = "Correct horse 7!" },
        Confirm = { Value = "Correct horse 7!" },
        Country = { Value = "Japan" },
        AcceptTerms = { Value = true },
    };

    [Fact]
    public void An_empty_form_has_something_wrong_with_every_field_but_shows_none_of_it_yet()
    {
        var form = new SignUpForm();
        Assert.Equal("Enter your name.", form.ErrorOf(Field.Name));
        Assert.Equal("Enter your email address.", form.ErrorOf(Field.Email));
        Assert.Equal("Use at least 8 characters.", form.ErrorOf(Field.Password));
        // Two empty passwords match: what is wrong is the first.
        Assert.Null(form.ErrorOf(Field.Confirm));
        Assert.Equal("Choose your country.", form.ErrorOf(Field.Country));
        Assert.Equal("Accept the terms to create the account.", form.ErrorOf(Field.Terms));
        Assert.All(Enum.GetValues<Field>(), field => Assert.Null(form.ShownError(field)));
    }

    [Fact]
    public void A_fields_error_shows_once_the_user_leaves_it_and_goes_as_soon_as_it_is_put_right()
    {
        var form = new SignUpForm();
        form.Email.Value = "ada@";
        Assert.Null(form.ShownError(Field.Email));
        form.Leave(Field.Email);
        Assert.Equal("That doesn't look like an email address.", form.ShownError(Field.Email));
        // The others still show nothing.
        Assert.Null(form.ShownError(Field.Name));

        form.Email.Value = "ada@example.com";
        Assert.Null(form.ShownError(Field.Email));
        form.Email.Value = "";
        Assert.Equal("Enter your email address.", form.ShownError(Field.Email));
    }

    [Fact]
    public void Trying_to_send_a_form_with_something_wrong_shows_every_error_and_gives_the_first_field_that_is_wrong()
    {
        var form = Filled();
        form.Email.Value = "not an address";
        form.Country.Value = "";
        Assert.Equal(Field.Email, form.Submit());
        Assert.False(form.Sent.Value);
        Assert.True(form.Tried.Value);
        Assert.Equal("That doesn't look like an email address.", form.ShownError(Field.Email));
        Assert.Equal("Choose your country.", form.ShownError(Field.Country));

        form.Email.Value = "ada@example.com";
        Assert.Equal(Field.Country, form.Submit());
        form.Country.Value = "Kenya";
        Assert.Null(form.Submit());
        Assert.True(form.Sent.Value);
    }

    [Fact]
    public void Passwords_that_differ_are_wrong_on_the_confirmation_and_short_ones_on_the_password()
    {
        var form = Filled();
        form.Confirm.Value = "Correct horse 7";
        Assert.Equal("The passwords don't match.", form.ErrorOf(Field.Confirm));
        Assert.Null(form.ErrorOf(Field.Password));
        form.Password.Value = form.Confirm.Value = "short";
        Assert.Equal("Use at least 8 characters.", form.ErrorOf(Field.Password));
        Assert.Null(form.ErrorOf(Field.Confirm));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("short", 0)]
    [InlineData("longenough", 1)]
    [InlineData("long enough too", 2)]
    [InlineData("Long enough too", 3)]
    [InlineData("Long enough 2 too!", 4)]
    [InlineData("Mixed7!x", 3)]
    public void The_strength_counts_length_mixed_case_and_digits_with_symbols(string password, int strength)
    {
        var form = new SignUpForm { Password = { Value = password } };
        Assert.Equal(strength, form.PasswordStrength());
    }

    [Theory]
    [InlineData("ada@example.com", true)]
    [InlineData("a.b+c@mail.example.org", true)]
    [InlineData("ada@example", false)]
    [InlineData("@example.com", false)]
    [InlineData("ada@@example.com", false)]
    [InlineData("ada@exa mple.com", false)]
    [InlineData("ada@example..com", false)]
    [InlineData("ada@.com", false)]
    [InlineData("ada", false)]
    public void An_email_address_needs_one_at_with_something_before_it_and_a_dotted_domain_after(string email, bool looksLikeOne) =>
        Assert.Equal(looksLikeOne, SignUpForm.LooksLikeEmail(email));

    [Fact]
    public void Starting_over_empties_the_form_and_forgets_what_was_left_and_tried()
    {
        var form = Filled();
        form.Plan.Value = Plan.Team;
        form.Newsletter.Value = true;
        form.Leave(Field.Name);
        Assert.Null(form.Submit());

        form.Reset();
        Assert.Equal("", form.Name.Value);
        Assert.Equal("", form.Country.Value);
        Assert.Equal(Plan.Free, form.Plan.Value);
        Assert.False(form.Newsletter.Value);
        Assert.False(form.AcceptTerms.Value);
        Assert.False(form.Tried.Value);
        Assert.False(form.Sent.Value);
        Assert.All(Enum.GetValues<Field>(), field => Assert.Null(form.ShownError(field)));
    }
}

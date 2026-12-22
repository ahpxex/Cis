using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// A font picked from the app's installed ones (<see cref="Window.Fonts"/>): a box that finds families by name, the
/// list of families, the styles the family has (its weights, upright and italic), the size, and a line of text drawn in
/// the font as picked (<see cref="PreviewText"/>).
/// </summary>
/// <remarks>
/// <para>
/// The families are the font source's (<see cref="FontLibrary.GetFamilyNames"/>), but for those whose names start with
/// a dot, which a system keeps to itself (macOS's interface fonts). The first picker of an app asks for them off the UI
/// thread, as a system lists every installed face to name them, and shows them once they come; the ones after find them
/// kept. Only the rows in view are made, however many families there are. A family the app sets that isn't among them
/// (not installed) is kept as it is, nothing chosen in the list.
/// </para>
/// <para>
/// The styles are those of the faces the family has: each face's weight and slant (a variable font's named instances,
/// or its weights in hundreds without them), named by the font, at the normal width where the family has one. Picking
/// another family keeps the style nearest the one picked (the same slant first, then the weight nearest); a weight the
/// app sets that no face has shows the style matching would choose for it, and is kept until the user picks a style.
/// </para>
/// <para>
/// Each part is a stop for Tab: the search box, the list (the arrow keys choose a family), the style (a pop-up button)
/// and the size (a number box: Up and Down step it by a point, as do its stepper's halves). It reads as a group (named
/// "Font" unless given an <see cref="Element.AccessibilityLabel"/>) whose value is the font as picked, holding a search
/// field, a list named "Family", a pop-up button named "Style", a text field named "Size", and a group named
/// "Preview" holding the line of text.
/// </para>
/// </remarks>
public class FontPicker : Element
{
    /// <summary>The width the picker asks for where its parent sets no limit.</summary>
    public const float DefaultWidth = 320;

    /// <summary>How tall the list of families is.</summary>
    public const float ListHeight = 180;

    /// <summary>How tall the preview is: the line of text, vertically centered, is cut off at its edges when larger.</summary>
    public const float PreviewHeight = 64;

    /// <summary>The least size the size box takes, in points.</summary>
    public const double MinimumSize = 1;

    /// <summary>The greatest size the size box takes, in points.</summary>
    public const double MaximumSize = 1000;

    private const float Spacing = 10;
    private const float SizeBoxWidth = 92;
    private const float SizeGap = 8;

    private readonly SearchBox _search;
    private readonly ReactiveList<string> _shown = new();
    private readonly ListBox<string> _families;
    private readonly ListFrame _frame;
    private readonly ComboBox _style;
    private readonly Label _sizeLabel;
    private readonly NumberBox _size;
    private readonly Preview _preview;
    private FontChoice _font = new("", 400, false, 13);
    // The families listed (those the library named, but the system's own), and the library they came from.
    private string[]? _all;
    private FontLibrary? _allFonts;
    private bool _loading;
    // The styles shown, and the family and library they are of.
    private FontStyleOption[] _styles = [];
    private string? _stylesFamily;
    private FontLibrary? _stylesFonts;
    // While the picker sets its parts itself: what they report then is the picker's own doing.
    private bool _updating;

    public FontPicker()
    {
        _search = new SearchBox { Placeholder = "Search Fonts", AccessibilityLabel = "Search fonts" };
        _families = new ListBox<string>(_shown, Row) { AccessibilityLabel = "Family" };
        _style = new ComboBox { AccessibilityLabel = "Style" };
        _sizeLabel = new Label("Size") { MaxLines = 1, Style = LabelStyle.Secondary, IsAccessibilityHidden = true };
        _size = new NumberBox { Minimum = MinimumSize, Maximum = MaximumSize, Step = 1, Decimals = 1, AccessibilityLabel = "Size", SelectsAllOnFocus = true };
        _preview = new Preview();
        _frame = new ListFrame();
        _frame.Add(_families);
        AddChild(_search);
        AddChild(_frame);
        AddChild(_style);
        AddChild(_sizeLabel);
        AddChild(_size);
        AddChild(_preview);
        _search.TextChanged += _ => ShowFamilies();
        _families.SelectionChanged += OnFamilyChosen;
        _style.SelectedIndexChanged += OnStyleChosen;
        _size.ValueChanged += size =>
        {
            if (!_updating) SetFont(_font with { Size = (float)size });
        };
        ShowFont();
    }

    /// <summary>
    /// The font picked: the family as the font source names it, the weight and slant of a style it has, and the size in
    /// points. Set, the picker shows it.
    /// </summary>
    public FontChoice Font
    {
        get => _font;
        set
        {
            ArgumentNullException.ThrowIfNull(value.Family, nameof(value));
            SetFont(value);
        }
    }

    /// <summary>The line of text the preview draws in the font: a pangram unless set.</summary>
    public string PreviewText
    {
        get => _preview.Text.Text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _preview.Text.Text = value;
        }
    }

    /// <summary>Raised with the new font whenever <see cref="Font"/> changes, by the user or by the app.</summary>
    public event Action<FontChoice>? FontChanged;

    /// <summary>The families the list shows now (all of them, or those the search finds), in order.</summary>
    internal IReadOnlyList<string> ShownFamilies => _shown.Peek();

    /// <summary>The names of the styles offered for the family picked.</summary>
    internal IReadOnlyList<string> StyleNames => _style.Items;

    private static Label Row(IReadOnlySignal<string> family)
    {
        var label = new Label { MaxLines = 1, VerticalAlignment = Alignment.Center };
        label.Bind(() => family.Value, name => label.Text = name);
        return label;
    }

    private void SetFont(FontChoice font)
    {
        if (_font == font) return;
        _font = font;
        ShowFont();
        FontChanged?.Invoke(font);
    }

    /// <summary>The parts show the font held: its family chosen in the list, its style, its size, the preview drawn in it.</summary>
    private void ShowFont()
    {
        _updating = true;
        try
        {
            ChooseInList(reveal: true);
            ShowStyles();
            _size.Value = Math.Clamp(_font.Size, MinimumSize, MaximumSize);
            var italic = _font.Italic ? Text.FontStyle.Italic : Text.FontStyle.Normal;
            _preview.Text.Font = new FontDescription(_font.Family.Length > 0 ? [_font.Family] : null, Math.Clamp(_font.Weight, 1, 1000), style: italic);
            _preview.Text.FontSize = _font.Size > 0 && float.IsFinite(_font.Size) ? _font.Size : float.NaN;
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }
        finally
        {
            _updating = false;
        }
    }

    // ---- families -----------------------------------------------------------------------------------------------

    protected override void OnAttached()
    {
        base.OnAttached();
        Window!.WhenOpened(_ => LoadFamilies());
    }

    /// <summary>Lists the window's families: at once where the library knows them, else once they come from a worker.</summary>
    private void LoadFamilies()
    {
        if (Window is not { IsOpen: true } window || _loading) return;
        var fonts = window.Fonts;
        if (ReferenceEquals(fonts, _allFonts)) return;
        if (fonts.KnownFamilyNames is { } known)
        {
            ListFamilies(fonts, known);
            return;
        }
        _loading = true;
        _ = window.Dispatcher.Observe(window.Dispatcher.Complete(Task.Run(fonts.GetFamilyNames), names =>
        {
            _loading = false;
            // Listed if the picker is still in a window of that library; a window it moved to since lists its own.
            if (!IsDisposed && Window is { IsOpen: true } now)
            {
                if (ReferenceEquals(now.Fonts, fonts)) ListFamilies(fonts, names);
                else LoadFamilies();
            }
            return true;
        }));
    }

    private void ListFamilies(FontLibrary fonts, IReadOnlyList<string> names)
    {
        var listed = new List<string>(names.Count);
        foreach (var name in names)
        {
            if (!name.StartsWith('.')) listed.Add(name);
        }
        _all = [.. listed];
        _allFonts = fonts;
        ShowFamilies();
        // The styles were of another library, if any.
        _updating = true;
        try
        {
            ShowStyles();
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>The list shows the families the search finds (all of them, searching nothing), the one picked chosen.</summary>
    private void ShowFamilies()
    {
        if (_all is not { } all) return;
        var search = _search.Text.Trim();
        _updating = true;
        try
        {
            if (search.Length == 0)
            {
                _shown.Reset(all);
            }
            else
            {
                var found = new List<string>();
                foreach (var name in all)
                {
                    if (name.Contains(search, StringComparison.CurrentCultureIgnoreCase)) found.Add(name);
                }
                _shown.Reset(found);
            }
            ChooseInList(reveal: true);
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Chooses the family picked in the list, if it shows there, scrolling to it with <paramref name="reveal"/>.</summary>
    private void ChooseInList(bool reveal)
    {
        var shown = _shown.Peek();
        for (var i = 0; i < shown.Count; i++)
        {
            if (!string.Equals(shown[i], _font.Family, StringComparison.OrdinalIgnoreCase)) continue;
            if (!_families.IsSelected(shown[i]) || _families.SelectedItems.Count != 1) _families.Select(shown[i]);
            if (reveal) _families.ScrollItemIntoView(shown[i]);
            return;
        }
        if (_families.SelectedItems.Count > 0) _families.ClearSelection();
    }

    private void OnFamilyChosen()
    {
        if (_updating || _families.SelectedItems.Count != 1) return;
        var family = _families.SelectedItems[0];
        if (string.Equals(family, _font.Family, StringComparison.Ordinal)) return;
        var styles = StylesOf(family);
        var (weight, italic) = Nearest(styles, _font.Weight, _font.Italic) is { } style ? (style.Weight, style.Italic) : (_font.Weight, _font.Italic);
        SetFont(_font with { Family = family, Weight = weight, Italic = italic });
    }

    // ---- styles -------------------------------------------------------------------------------------------------

    /// <summary>The styles of <paramref name="family"/> in the window's library; none while the picker isn't in an open window.</summary>
    private FontStyleOption[] StylesOf(string family)
    {
        if (Window is not { IsOpen: true } window || family.Length == 0) return [];
        var fonts = window.Fonts;
        if (ReferenceEquals(fonts, _stylesFonts) && string.Equals(family, _stylesFamily, StringComparison.OrdinalIgnoreCase)) return _styles;
        return FontStyleOption.Of(fonts.GetFamily(family));
    }

    /// <summary>The style box offers the family's styles, the one picked chosen (or the one matching would choose for it).</summary>
    private void ShowStyles()
    {
        var fonts = Window is { IsOpen: true } window ? window.Fonts : null;
        if (!ReferenceEquals(fonts, _stylesFonts) || !string.Equals(_font.Family, _stylesFamily, StringComparison.OrdinalIgnoreCase))
        {
            _styles = StylesOf(_font.Family);
            _stylesFonts = fonts;
            _stylesFamily = _font.Family;
            var names = new string[_styles.Length];
            for (var i = 0; i < names.Length; i++) names[i] = _styles[i].Name;
            _style.Items = names;
            _style.Placeholder = names.Length == 0 ? "No Styles" : null;
        }
        _style.SelectedIndex = Nearest(_styles, _font.Weight, _font.Italic) is { } nearest ? Array.IndexOf(_styles, nearest) : -1;
        // The picker reads the style by the name its family gives it.
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
    }

    private void OnStyleChosen(int index)
    {
        if (_updating || index < 0) return;
        var style = _styles[index];
        SetFont(_font with { Weight = style.Weight, Italic = style.Italic });
    }

    /// <summary>
    /// The style nearest <paramref name="weight"/> and <paramref name="italic"/>: of the same slant if any, the weight
    /// itself or else the nearest (the lighter of two as near); null for none.
    /// </summary>
    internal static FontStyleOption? Nearest(IReadOnlyList<FontStyleOption> styles, int weight, bool italic)
    {
        FontStyleOption? best = null;
        var bestScore = int.MaxValue;
        foreach (var style in styles)
        {
            var score = (style.Italic == italic ? 0 : 10_000) + (Math.Abs(style.Weight - weight) * 2) + (style.Weight > weight ? 1 : 0);
            if (score >= bestScore) continue;
            best = style;
            bestScore = score;
        }
        return best;
    }

    // ---- layout -------------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        var width = float.IsFinite(available.Width) ? available.Width : DefaultWidth;
        var unbounded = new Size(width, float.PositiveInfinity);
        _search.Measure(unbounded);
        _frame.Measure(new Size(width, ListHeight));
        _sizeLabel.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
        _size.Measure(new Size(SizeBoxWidth, float.PositiveInfinity));
        _style.Measure(new Size(StyleWidth(width), float.PositiveInfinity));
        _preview.Measure(new Size(width, PreviewHeight));
        var row = MathF.Max(_style.DesiredSize.Height, MathF.Max(_size.DesiredSize.Height, _sizeLabel.DesiredSize.Height));
        return new Size(width, _search.DesiredSize.Height + Spacing + ListHeight + Spacing + row + Spacing + PreviewHeight);
    }

    /// <summary>The room the style box has in a picker <paramref name="width"/> wide: what the size's label and box leave.</summary>
    private float StyleWidth(float width) => MathF.Max(0, width - SizeBoxWidth - SizeGap - _sizeLabel.DesiredSize.Width - (2 * SizeGap));

    protected override void ArrangeOverride(Rect content)
    {
        var x = content.X;
        var y = content.Y;
        var width = content.Width;
        _search.Arrange(new Rect(x, y, width, _search.DesiredSize.Height));
        y += _search.DesiredSize.Height + Spacing;
        _frame.Arrange(new Rect(x, y, width, ListHeight));
        y += ListHeight + Spacing;
        var row = MathF.Max(_style.DesiredSize.Height, MathF.Max(_size.DesiredSize.Height, _sizeLabel.DesiredSize.Height));
        float Middle(float height) => y + MathF.Round((row - height) / 2);
        var styleWidth = StyleWidth(width);
        _style.Arrange(new Rect(x, Middle(_style.DesiredSize.Height), styleWidth, _style.DesiredSize.Height));
        var sizeX = content.Right - SizeBoxWidth;
        _size.Arrange(new Rect(sizeX, Middle(_size.DesiredSize.Height), SizeBoxWidth, _size.DesiredSize.Height));
        var labelWidth = _sizeLabel.DesiredSize.Width;
        _sizeLabel.Arrange(new Rect(sizeX - SizeGap - labelWidth, Middle(_sizeLabel.DesiredSize.Height), labelWidth, _sizeLabel.DesiredSize.Height));
        y += row + Spacing;
        _preview.Arrange(new Rect(x, y, width, PreviewHeight));
    }

    // ---- accessibility ------------------------------------------------------------------------------------------

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    protected internal override string? DefaultAccessibilityLabel => "Font";

    /// <summary>The font as picked, in words: "Georgia Bold Italic, 17 points".</summary>
    protected internal override string? AccessibilityValue
    {
        get
        {
            if (_font.Family.Length == 0) return null;
            var style = _style.SelectedIndex >= 0 && _styles[_style.SelectedIndex] is var chosen && chosen.Weight == _font.Weight && chosen.Italic == _font.Italic
                ? chosen.Name
                : FontStyleOption.NameOf(_font.Weight, _font.Italic);
            return string.Create(CultureInfo.CurrentCulture, $"{_font.Family} {style}, {_font.Size:0.#} points");
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Family", _font.Family);
        details.Add("Weight", ElementDetails.Number(_font.Weight));
        details.Add("Italic", ElementDetails.Bool(_font.Italic));
        details.Add("Size", ElementDetails.Number(_font.Size));
        details.Add("Families", ElementDetails.Number(_all?.Length ?? 0));
    }

    /// <summary>The edge around the list: the theme's control border, its rows clipped to the rounded corners.</summary>
    private sealed class ListFrame : Box
    {
        public ListFrame() => ClipToBounds = true;

        protected override Thickness DefaultPadding => new(1);

        protected override CornerRadius DefaultCornerRadius => new(8);

        private protected override float DefaultBorderWidth => 1;

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            context.FillRectangle(bounds, theme.Background, CornerRadius);
            context.DrawBorder(bounds, DefaultBorderWidth, theme.ControlBorder, CornerRadius);
            base.OnRender(context);
        }
    }

    /// <summary>The line of text in the font picked, on the theme's muted fill, cut off at the edges when larger than it.</summary>
    private sealed class Preview : Element
    {
        private const float Inset = 12;

        public Preview()
        {
            ClipToBounds = true;
            Text = new Label("The quick brown fox jumps over the lazy dog") { MaxLines = 1, MayOverflow = true };
            AddChild(Text);
            AccessibilityLabel = "Preview";
        }

        public Label Text { get; }

        protected override CornerRadius DefaultCornerRadius => new(8);

        protected override Size MeasureOverride(Size available)
        {
            Text.Measure(new Size(MathF.Max(0, available.Width - (2 * Inset)), float.PositiveInfinity));
            return new Size(float.IsFinite(available.Width) ? available.Width : DefaultWidth, PreviewHeight);
        }

        protected override void ArrangeOverride(Rect content)
        {
            // Centered down the preview, a line larger than it reaching past its edges, which cut it off.
            var height = Text.DesiredSize.Height;
            Text.Arrange(new Rect(content.X + Inset, content.Y + MathF.Round((content.Height - height) / 2), MathF.Max(0, content.Width - (2 * Inset)), height));
        }

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
            context.FillRectangle(rect, theme.Muted, CornerRadius);
            context.DrawBorder(rect, 1, theme.Border, CornerRadius);
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;
    }
}

/// <summary>A style of a family to pick: what the font calls it, its weight (100 to 900) and whether it slants.</summary>
internal sealed record FontStyleOption(string Name, int Weight, bool Italic)
{
    private static readonly string[] s_weightNames = ["Thin", "Extra Light", "Light", "Regular", "Medium", "Semibold", "Bold", "Extra Bold", "Black"];

    /// <summary>
    /// The styles of a family's faces, one per weight and slant, upright first, then by weight: each face's (a variable
    /// font's named instances, or its weights in hundreds without them), those at the normal width where there are any.
    /// </summary>
    public static FontStyleOption[] Of(IReadOnlyList<FontFace> faces)
    {
        // Each with whether it is of the normal width, and whether its other axes are at their defaults.
        var found = new List<(FontStyleOption Style, bool NormalWidth, bool Plain)>();
        foreach (var face in faces)
        {
            var italic = face.Style != Text.FontStyle.Normal;
            VariationAxis? weightAxis = null;
            foreach (var axis in face.Axes)
            {
                if (axis.Tag == "wght") weightAxis = axis;
            }
            if (face.NamedInstances.Count > 0)
            {
                foreach (var instance in face.NamedInstances)
                {
                    var (weight, slants, normalWidth, plain) = (face.Weight, italic, face.Width == 5, true);
                    foreach (var variation in instance.Variations)
                    {
                        switch (variation.Tag)
                        {
                            case "wght":
                                weight = (int)MathF.Round(variation.Value);
                                break;
                            case "ital":
                                slants |= variation.Value >= 0.5f;
                                break;
                            case "slnt":
                                slants |= variation.Value != 0;
                                break;
                            case "wdth":
                                normalWidth = MathF.Abs(variation.Value - 100) < 0.5f;
                                break;
                            default:
                                plain &= IsDefault(face, variation);
                                break;
                        }
                    }
                    var name = instance.Name.Length > 0 ? instance.Name : NameOf(weight, slants);
                    found.Add((new FontStyleOption(name, Math.Clamp(weight, 1, 1000), slants), normalWidth, plain));
                }
            }
            else if (weightAxis is not null)
            {
                for (var weight = 100; weight <= 900; weight += 100)
                {
                    if (weight >= weightAxis.Minimum && weight <= weightAxis.Maximum) found.Add((new FontStyleOption(NameOf(weight, italic), weight, italic), face.Width == 5, true));
                }
            }
            else
            {
                var name = face.SubfamilyName.Length > 0 ? face.SubfamilyName : NameOf(face.Weight, italic);
                found.Add((new FontStyleOption(name, face.Weight, italic), face.Width == 5, true));
            }
        }
        var anyNormal = found.Exists(f => f.NormalWidth);
        var styles = new List<FontStyleOption>();
        // The plain ones first, so that of two at the same weight and slant (a display size's and the text's) the
        // text's is kept.
        foreach (var plainFirst in new[] { true, false })
        {
            foreach (var (style, normalWidth, plain) in found)
            {
                if (plain != plainFirst || (anyNormal && !normalWidth)) continue;
                if (!styles.Exists(s => s.Weight == style.Weight && s.Italic == style.Italic)) styles.Add(style);
            }
        }
        styles.Sort(static (a, b) => a.Italic != b.Italic ? a.Italic.CompareTo(b.Italic) : a.Weight.CompareTo(b.Weight));
        return [.. styles];
    }

    private static bool IsDefault(FontFace face, FontVariation variation)
    {
        foreach (var axis in face.Axes)
        {
            if (axis.Tag == variation.Tag) return MathF.Abs(axis.Default - variation.Value) < 0.01f;
        }
        return true;
    }

    /// <summary>A style's name by its weight and slant, as fonts name them: "Semibold", "Bold Italic", "Italic".</summary>
    public static string NameOf(int weight, bool italic)
    {
        var name = s_weightNames[Math.Clamp((int)MathF.Round(weight / 100f) - 1, 0, s_weightNames.Length - 1)];
        return !italic ? name : name == "Regular" ? "Italic" : name + " Italic";
    }
}

namespace Cis.Text;

/// <summary>The direction scripts are written in horizontally, as HarfBuzz's <c>hb_script_get_horizontal_direction</c> gives it.</summary>
internal static class ScriptDirections
{
    /// <summary>Whether the script is written right to left.</summary>
    public static bool IsRightToLeft(Script script) => script is
        Script.Arabic or Script.Hebrew or Script.Syriac or Script.Thaana or Script.Cypriot or Script.Kharoshthi or
        Script.Phoenician or Script.Nko or Script.Lydian or Script.Avestan or Script.ImperialAramaic or
        Script.InscriptionalPahlavi or Script.InscriptionalParthian or Script.OldSouthArabian or Script.OldTurkic or
        Script.Samaritan or Script.Mandaic or Script.MeroiticCursive or Script.MeroiticHieroglyphs or Script.Manichaean or
        Script.MendeKikakui or Script.Nabataean or Script.OldNorthArabian or Script.Palmyrene or Script.PsalterPahlavi or
        Script.Hatran or Script.Adlam or Script.HanifiRohingya or Script.OldSogdian or Script.Sogdian or Script.Elymaic or
        Script.Chorasmian or Script.Yezidi or Script.OldUyghur or Script.Garay or Script.Sidetic;

    /// <summary>
    /// Whether the script has a direction of its own: a few historic scripts were written either way (boustrophedon),
    /// so text in them is shaped in whatever direction it is laid out in.
    /// </summary>
    public static bool HasDirection(Script script) => script is not (Script.OldHungarian or Script.OldItalic or Script.Runic or Script.Tifinagh);
}

using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// What a piece of code is signed as: its identifier, its team (for a signature by an Apple-issued identity), whether it
/// is signed ad hoc, and its designated requirement (the code signing requirement that says which code is "the same
/// app", in Apple's requirement language). Read from the running process (<see cref="OfRunningApp"/>) or from a bundle
/// on disk (<see cref="OfBundle"/>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CheckUpdate"/> decides whether a new bundle is a version of this code. What "matches" means:
/// </para>
/// <list type="bullet">
/// <item><b>Signed by an identity</b> (Developer ID, or any certificate): the new bundle's signature must be valid and
/// satisfy this code's designated requirement, which for a Developer ID app is its identifier and its team's
/// certificate chain to Apple (the rule the system itself uses for "the same app", for keychain items and privacy
/// permissions); and its identifier, and team when there is one, must be this code's. A bundle signed ad hoc never
/// satisfies it.</item>
/// <item><b>Signed ad hoc</b> (no identity, as a Cis app bundle is published): its designated requirement is its own
/// code hash, which no other version can have. Such an app is updated only if it allows it
/// (<see cref="UpdateInstallOptions.AllowAdHocSigned"/>), and then the new bundle's signature must be valid and whole
/// (every file sealed, nothing added) with the same identifier. Nothing in an ad hoc signature names who made it: the
/// publisher's signature over the update feed is then the only proof of origin.</item>
/// <item><b>Not signed</b>: never updated, as there is nothing to check a new version against.</item>
/// </list>
/// <para>
/// Validity is checked strictly, as Gatekeeper does: every architecture, nested code, no unsealed files, no symbolic link
/// out of the bundle.
/// </para>
/// </remarks>
internal sealed unsafe class MacCodeIdentity
{
    private const uint ValidityFlags = Security.CheckAllArchitectures | Security.CheckNestedCode | Security.StrictValidate | Security.RestrictSymlinks;

    public MacCodeIdentity(string? identifier, string? team, bool isAdHoc, string? designatedRequirement)
    {
        Identifier = identifier;
        Team = team;
        IsAdHoc = isAdHoc;
        DesignatedRequirement = designatedRequirement;
    }

    /// <summary>The code's identifier (an app's is its bundle identifier, unless it was signed with another); null if unsigned.</summary>
    public string? Identifier { get; }

    /// <summary>The team of the identity that signed it, for an Apple-issued one; null otherwise.</summary>
    public string? Team { get; }

    public bool IsSigned => Identifier is not null;

    public bool IsAdHoc { get; }

    /// <summary>The designated requirement as text; null if unsigned.</summary>
    public string? DesignatedRequirement { get; }

    /// <summary>The running process's identity, and the path of the code it runs (its bundle, for an app); null if the system won't say.</summary>
    public static (MacCodeIdentity Identity, string Path)? OfRunningApp()
    {
        nint self = 0;
        if (Security.SecCodeCopySelf(0, &self) != Security.Success) return null;
        try
        {
            nint url = 0;
            if (Security.SecCodeCopyPath(self, 0, &url) != Security.Success) return null;
            string? path;
            try
            {
                path = CoreFoundation.FilePath(url);
            }
            finally
            {
                CoreFoundation.CFRelease(url);
            }
            return path is null ? null : (Read(self), path);
        }
        finally
        {
            CoreFoundation.CFRelease(self);
        }
    }

    /// <summary>The identity of the bundle (or other code) at <paramref name="path"/>, as its signature says, without checking it.</summary>
    /// <exception cref="InvalidOperationException">There is no code there.</exception>
    public static MacCodeIdentity OfBundle(string path)
    {
        var code = StaticCode(path);
        try
        {
            return Read(code);
        }
        finally
        {
            CoreFoundation.CFRelease(code);
        }
    }

    private static nint StaticCode(string path)
    {
        var url = CoreFoundation.CreateFileUrl(path);
        if (url == 0) throw new InvalidOperationException($"'{path}' can't be named to the system.");
        try
        {
            nint code = 0;
            var status = Security.SecStaticCodeCreateWithPath(url, 0, &code);
            return status == Security.Success ? code : throw new InvalidOperationException($"There is no code at {path}: {Security.Describe(status)}");
        }
        finally
        {
            CoreFoundation.CFRelease(url);
        }
    }

    /// <summary>Reads what <paramref name="code"/> (static or running) is signed as.</summary>
    private static MacCodeIdentity Read(nint code)
    {
        nint information = 0;
        if (Security.SecCodeCopySigningInformation(code, Security.SigningInformation, &information) != Security.Success || information == 0)
        {
            return new MacCodeIdentity(null, null, false, null);
        }
        try
        {
            var identifier = CoreFoundation.ToManagedString(Security.SigningInformationValue(information, "kSecCodeInfoIdentifier"));
            if (identifier is null) return new MacCodeIdentity(null, null, false, null);
            var team = CoreFoundation.ToManagedString(Security.SigningInformationValue(information, "kSecCodeInfoTeamIdentifier"));
            var adHoc = CoreFoundation.TryGetInt64(Security.SigningInformationValue(information, "kSecCodeInfoFlags"), out var flags)
                && (flags & Security.SignatureAdhoc) != 0;
            return new MacCodeIdentity(identifier, string.IsNullOrEmpty(team) ? null : team, adHoc, Requirement(code));
        }
        finally
        {
            CoreFoundation.CFRelease(information);
        }
    }

    private static string? Requirement(nint code)
    {
        nint requirement = 0;
        if (Security.SecCodeCopyDesignatedRequirement(code, 0, &requirement) != Security.Success) return null;
        try
        {
            nint text = 0;
            if (Security.SecRequirementCopyString(requirement, 0, &text) != Security.Success) return null;
            try
            {
                return CoreFoundation.ToManagedString(text);
            }
            finally
            {
                CoreFoundation.CFRelease(text);
            }
        }
        finally
        {
            CoreFoundation.CFRelease(requirement);
        }
    }

    /// <summary>
    /// The requirement a new version of this code must satisfy, as text; or why there is none (the code isn't signed,
    /// or is signed ad hoc and the app doesn't allow that).
    /// </summary>
    internal string RequirementForUpdate(bool allowAdHoc)
    {
        if (!IsSigned)
        {
            throw Mismatch("The running app isn't signed, so no update can be checked against it.");
        }
        if (IsAdHoc)
        {
            if (!allowAdHoc)
            {
                throw Mismatch("The running app is signed ad hoc, with no identity an update could be checked against; the app doesn't allow updating it so.");
            }
            return $"identifier {Quoted(Identifier!)}";
        }
        return DesignatedRequirement ?? throw Mismatch("The system gives no designated requirement for the running app.");
    }

    /// <summary>
    /// Checks that the bundle at <paramref name="path"/> is a version of this code: its signature valid, strictly, and
    /// satisfying <see cref="RequirementForUpdate"/>, with this code's identifier and team. Reads every file the
    /// bundle seals.
    /// </summary>
    /// <exception cref="UpdateInstallException">It isn't (<see cref="UpdateInstallProblem.SignatureMismatch"/>).</exception>
    public void CheckUpdate(string path, bool allowAdHoc)
    {
        var requirementText = RequirementForUpdate(allowAdHoc);
        nint requirement = 0;
        var text = CoreFoundation.CreateString(requirementText);
        try
        {
            var status = Security.SecRequirementCreateWithString(text, 0, &requirement);
            if (status != Security.Success) throw Mismatch($"The running app's requirement can't be read ({Security.Describe(status)}).");
        }
        finally
        {
            CoreFoundation.CFRelease(text);
        }
        try
        {
            nint code;
            try
            {
                code = StaticCode(path);
            }
            catch (InvalidOperationException ex)
            {
                throw Mismatch($"The update's code can't be read: {ex.Message}");
            }
            try
            {
                nint errors = 0;
                var status = Security.SecStaticCodeCheckValidityWithErrors(code, ValidityFlags, requirement, &errors);
                if (status != Security.Success)
                {
                    var why = CoreFoundation.ErrorDescription(errors) ?? Security.Describe(status);
                    if (errors != 0) CoreFoundation.CFRelease(errors);
                    if (status == Security.Unsigned) throw Mismatch("The update isn't signed.");
                    // Said by what the update claims to be, when that is what differs (only to explain the refusal).
                    var claimed = Read(code);
                    if (claimed.IsSigned && !string.Equals(claimed.Identifier, Identifier, StringComparison.Ordinal))
                    {
                        throw Mismatch($"The update is signed as '{claimed.Identifier}', not as this app ('{Identifier}').");
                    }
                    throw Mismatch($"The update's code signature isn't valid, or isn't the running app's: {why}");
                }
            }
            finally
            {
                CoreFoundation.CFRelease(code);
            }
        }
        finally
        {
            CoreFoundation.CFRelease(requirement);
        }
        // The requirement says as much for a signature by an identity; said again here, so an ad hoc requirement or an
        // app's own designated requirement that leaves either out can't let another app or team through.
        var update = OfBundle(path);
        if (!string.Equals(update.Identifier, Identifier, StringComparison.Ordinal))
        {
            throw Mismatch($"The update is signed as '{update.Identifier}', not as this app ('{Identifier}').");
        }
        if (Team is not null && !string.Equals(update.Team, Team, StringComparison.Ordinal))
        {
            throw Mismatch($"The update is signed by team '{update.Team ?? "none"}', not by this app's ('{Team}').");
        }
    }

    /// <summary>A string in the requirement language: in quotes, with only the characters an identifier has.</summary>
    internal static string Quoted(string identifier)
    {
        foreach (var c in identifier)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
            {
                throw Mismatch($"The app's identifier '{identifier}' has characters no requirement is written with.");
            }
        }
        return $"\"{identifier}\"";
    }

    private static UpdateInstallException Mismatch(string message) => new(UpdateInstallProblem.SignatureMismatch, message);
}

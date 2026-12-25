namespace Cis.Platform;

/// <summary>
/// That the app opens again once this process has ended (<see cref="IPlatform.RelaunchAfterExit"/>, and after an update
/// <see cref="IUpdateInstaller.RelaunchAfterExit"/>).
/// </summary>
public interface IRelaunch
{
    /// <summary>The app won't be opened when this process ends after all.</summary>
    void Cancel();

    /// <summary>Checks what an app asks to be given as it is opened again (<see cref="IPlatform.RelaunchAfterExit"/>): no system passes a null character on.</summary>
    /// <exception cref="ArgumentNullException">The list or an argument is null.</exception>
    /// <exception cref="ArgumentException">An argument holds a null character.</exception>
    static void CheckArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (var argument in arguments)
        {
            ArgumentNullException.ThrowIfNull(argument, nameof(arguments));
            if (argument.Contains('\0')) throw new ArgumentException("An argument can't hold a null character.", nameof(arguments));
        }
    }
}

namespace Cis.Reactive;

/// <summary>Something an <see cref="Owner"/> can own: it remembers where in the owner's list it is, so letting go of it is immediate.</summary>
internal interface IOwned : IDisposable
{
    /// <summary>Where the owner keeps it; only the owner sets it.</summary>
    int SlotInOwner { get; set; }
}

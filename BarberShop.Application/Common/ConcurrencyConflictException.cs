namespace BarberShop.Application.Common;

/// <summary>
/// Two requests tried to change the same thing at once and the database
/// aborted one of them to break the tie.
///
/// This is not a fault: it means the caller lost a race it was always allowed
/// to enter, and the right answer is usually the same one it would have got
/// by arriving a moment later ("that slot is taken"). It exists so the
/// application layer can say that without referencing a database driver —
/// the translation from provider-specific error numbers lives in
/// Infrastructure, where those types belong.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message, Exception inner)
        : base(message, inner) { }

    public ConcurrencyConflictException(string message)
        : base(message) { }

    /// <summary>
    /// True when the operation never got as far as a write:
    /// IUnitOfWork.RunLockedAsync gave up waiting for its lock because other
    /// requests held it for the whole timeout.
    ///
    /// That says nothing about the thing the caller was after. A refused
    /// write means "someone else took it" — for a booking, "that slot is
    /// taken" — but a lock that never came means only "busy, try again": the
    /// slot may well be free. So a caller that answers a lost write with its
    /// own message lets this one through, to the generic 409.
    /// </summary>
    public bool LockNotAcquired { get; init; }
}

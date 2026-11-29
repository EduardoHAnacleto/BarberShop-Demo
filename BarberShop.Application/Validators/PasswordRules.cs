namespace BarberShop.Application.Validators;

/// <summary>
/// Password length rules, in one place because the three entry points have to
/// agree with each other and with the client.
/// </summary>
public static class PasswordRules
{
    /// <summary>
    /// Minimum for a password being <i>set</i> — register, reset, change, and
    /// an admin creating an account. Matches MIN_PASSWORD_LENGTH in the
    /// frontend's utils/validation.ts; if one moves, move both, or the form
    /// accepts something the API then refuses.
    /// </summary>
    public const int MinimumNew = 8;

    /// <summary>
    /// Minimum for a password being <i>offered</i> at sign-in, deliberately
    /// lower than <see cref="MinimumNew"/>. Accounts created before the
    /// minimum rose still hold six- and seven-character passwords, and
    /// validating sign-in against the new floor would not ask them to change
    /// it — it would lock them out of their own account with a 400 before the
    /// credentials were ever checked.
    /// </summary>
    public const int MinimumExisting = 6;
}

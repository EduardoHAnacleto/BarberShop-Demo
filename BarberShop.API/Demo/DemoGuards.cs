using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;

namespace BarberShop.API.Demo;

// The demo logins are shared by every visitor. These decorators — registered
// only in the Portfolio environment — keep them usable: nobody can change
// their credentials, role or active flag, delete them, or lock them out by
// typing wrong passwords. Every other account (including ones visitors
// register themselves) goes through the real services untouched.
internal static class DemoGuardMessages
{
    public const string ReadOnlyAccount =
        "Demo accounts are shared by every visitor, so they can't be changed or deleted. " +
        "Register your own account to try this flow — demo data resets automatically.";
}

public sealed class DemoAuthServiceGuard(
    IAuthService inner,
    IUnitOfWork uow,
    ILogger<DemoAuthServiceGuard> logger) : IAuthService
{
    public async Task<Result<AuthResponseDTO>> LoginAsync(LoginDTO dto)
    {
        var result = await inner.LoginAsync(dto);

        // A public password makes the 5-strike lockout pointless for these
        // accounts, and it would let one visitor lock everyone else out.
        if (!result.Success && DemoAccounts.IsDemoAccount(dto.Email))
        {
            var user = await uow.Users.GetByEmailAsync(dto.Email.Trim().ToLowerInvariant());
            if (user is { } && (user.FailedLoginAttempts > 0 || user.LockoutEnd is not null))
            {
                user.FailedLoginAttempts = 0;
                user.LockoutEnd = null;
                uow.Users.Update(user);
                await uow.SaveAsync();
            }
        }

        return result;
    }

    public async Task<Result<bool>> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        if (await IsDemoUserAsync(userId))
            return Result<bool>.Fail(DemoGuardMessages.ReadOnlyAccount);
        return await inner.ChangePasswordAsync(userId, currentPassword, newPassword);
    }

    public Task ForgotPasswordAsync(string email)
    {
        if (DemoAccounts.IsDemoAccount(email))
        {
            logger.LogInformation("Forgot-password ignored for shared demo account {Email}", email);
            return Task.CompletedTask;
        }
        return inner.ForgotPasswordAsync(email);
    }

    public Task<Result<AuthResponseDTO>> GoogleLoginAsync(GoogleLoginDTO dto) => inner.GoogleLoginAsync(dto);
    public Task<Result<AuthResponseDTO>> RegisterAsync(RegisterDTO dto) => inner.RegisterAsync(dto);
    public Task<Result<bool>> UnlockUserAsync(int userId) => inner.UnlockUserAsync(userId);
    // Logout rotates the user's security stamp, which revokes every token of
    // that account. For a shared demo login that would sign out every other
    // visitor using it, so the stamp is left alone; the caller's client still
    // drops its own token. Visitor-registered accounts log out normally.
    public async Task<Result<bool>> LogoutAsync(int userId)
    {
        if (await IsDemoUserAsync(userId))
        {
            logger.LogInformation("Logout of shared demo account {UserId}: stamp kept", userId);
            return Result<bool>.Ok(true);
        }
        return await inner.LogoutAsync(userId);
    }
    public Task<Result<bool>> ResetPasswordAsync(string token, string newPassword)
        => inner.ResetPasswordAsync(token, newPassword);

    private async Task<bool> IsDemoUserAsync(int userId)
        => DemoAccounts.IsDemoAccount((await uow.Users.GetByIdAsync(userId))?.Email);
}

public sealed class DemoUsersServiceGuard(IUsersService inner, IUnitOfWork uow) : IUsersService
{
    public async Task<Result<UserResponseDTO>> Update(int id, UserRequestDTO dto)
    {
        if (await IsDemoUserAsync(id))
            return Result<UserResponseDTO>.Fail(DemoGuardMessages.ReadOnlyAccount);
        return await inner.Update(id, dto);
    }

    public async Task<Result<UserResponseDTO>> Delete(int id)
    {
        if (await IsDemoUserAsync(id))
            return Result<UserResponseDTO>.Fail(DemoGuardMessages.ReadOnlyAccount);
        return await inner.Delete(id);
    }

    public Task<List<UserResponseDTO>> GetAllAsync() => inner.GetAllAsync();
    public Task<PagedResult<UserResponseDTO>> GetAllAsync(PaginationParams pagination) => inner.GetAllAsync(pagination);
    public Task<UserResponseDTO?> GetByIdAsync(int id) => inner.GetByIdAsync(id);
    public Task<Result<UserResponseDTO>> Create(UserRequestDTO dto) => inner.Create(dto);

    private async Task<bool> IsDemoUserAsync(int id)
        => DemoAccounts.IsDemoAccount((await uow.Users.GetByIdAsync(id))?.Email);
}

// Never talks to an SMTP server, whatever Email:* says — a public demo must
// not be usable to send mail to arbitrary addresses typed into its forms.
public sealed class DemoEmailService(ILogger<DemoEmailService> logger) : IEmailService
{
    public Task SendAsync(string toEmail, string toName, string subject, string htmlBody)
    {
        logger.LogInformation("[demo] Email not sent — {Subject} to {ToEmail}", subject, toEmail);
        logger.LogDebug("[demo] Email body:\n{Body}", htmlBody);
        return Task.CompletedTask;
    }
}

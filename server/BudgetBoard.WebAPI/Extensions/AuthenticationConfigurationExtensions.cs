using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace BudgetBoard.WebAPI.Extensions;

public static class AuthenticationConfigurationExtensions
{
    /// <summary>
    /// Sets up logins that are kept in a cookie.
    /// </summary>
    public static AuthenticationBuilder AddBudgetBoardAuthentication(
        this IServiceCollection services
    )
    {
        return services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ApplicationScheme;
                options.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
            })
            .AddCookie(
                IdentityConstants.ApplicationScheme,
                options =>
                {
                    options.ExpireTimeSpan = TimeSpan.FromDays(30);
                    // Using the app renews the cookie, so it only expires when the app isn't used.
                    options.SlidingExpiration = true;
                }
            )
            // For two-factor logins: which devices to trust, and who is logging in while they
            // enter their code.
            .AddCookie(IdentityConstants.TwoFactorRememberMeScheme)
            .AddCookie(IdentityConstants.TwoFactorUserIdScheme);
    }
}

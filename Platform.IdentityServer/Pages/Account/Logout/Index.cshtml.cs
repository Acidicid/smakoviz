using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Platform.IdentityServer.Data;

namespace Platform.IdentityServer.Pages.Account.Logout;

/// <summary>Вихід (end session): видаляє cookie входу і, якщо клієнт передав post_logout_redirect_uri, повертає туди.</summary>
[AllowAnonymous]
public class IndexModel(SignInManager<ApplicationUser> signIn, IIdentityServerInteractionService interaction) : PageModel
{
    public async Task<IActionResult> OnGet(string? logoutId)
    {
        await signIn.SignOutAsync();
        var context = await interaction.GetLogoutContextAsync(logoutId);
        return string.IsNullOrEmpty(context?.PostLogoutRedirectUri) ? Page() : Redirect(context.PostLogoutRedirectUri);
    }
}

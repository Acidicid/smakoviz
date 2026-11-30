using System.ComponentModel.DataAnnotations;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Platform.IdentityServer.Data;

namespace Platform.IdentityServer.Pages.Account.Login;

/// <summary>
/// Сторінка логіну (Quickstart UI). Сюди IdentityServer перенаправляє користувача під час Authorization Code flow
/// (postman, swagger) з returnUrl = /connect/authorize/callback?…; після входу повертаємо його туди.
/// </summary>
[AllowAnonymous]
public class IndexModel(
    IIdentityServerInteractionService interaction,
    SignInManager<ApplicationUser> signIn,
    UserManager<ApplicationUser> users,
    IEventService events) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? ClientName { get; private set; }

    public async Task OnGet(string? returnUrl)
    {
        Input.ReturnUrl = returnUrl;
        ClientName = (await interaction.GetAuthorizationContextAsync(returnUrl))?.Client.ClientName;
    }

    public async Task<IActionResult> OnPost()
    {
        var context = await interaction.GetAuthorizationContextAsync(Input.ReturnUrl);

        if (Input.Button != "login")
        {
            if (context is null)
                return Redirect("~/");
            await interaction.DenyAuthorizationAsync(context, AuthorizationError.AccessDenied);   // клієнт отримає access_denied
            return Redirect(Input.ReturnUrl!);
        }

        if (!ModelState.IsValid)
            return Page();

        var result = await signIn.PasswordSignInAsync(Input.Username!, Input.Password!, Input.RememberLogin, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            var user = await users.FindByNameAsync(Input.Username!);
            await events.RaiseAsync(new UserLoginSuccessEvent(user!.UserName, user.Id, user.UserName,
                clientId: context?.Client.ClientId));

            if (context is not null || interaction.IsValidReturnUrl(Input.ReturnUrl ?? ""))
                return Redirect(Input.ReturnUrl!);
            return Redirect("~/");
        }

        await events.RaiseAsync(new UserLoginFailureEvent(Input.Username, result.IsLockedOut ? "locked out" : "invalid credentials",
            clientId: context?.Client.ClientId));
        ModelState.AddModelError(string.Empty, result.IsLockedOut
            ? "Обліковий запис тимчасово заблоковано (забагато спроб)."
            : "Невірне ім'я користувача або пароль.");
        ClientName = context?.Client.ClientName;
        return Page();
    }

    public sealed class InputModel
    {
        [Required] public string? Username { get; set; }
        [Required] public string? Password { get; set; }
        public bool RememberLogin { get; set; }
        public string? ReturnUrl { get; set; }
        public string? Button { get; set; }
    }
}

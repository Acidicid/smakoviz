using Delivery.Bll.Services;

namespace Delivery.Api.Security;

/// <summary>ICurrentUser з claims поточного HTTP/gRPC-запиту (Лаб. 09). Без запиту (фонові сервіси) — "delivery-api".</summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? UserId => accessor.HttpContext?.User.GetUserId();

    public string Name => accessor.HttpContext?.User.Identity?.IsAuthenticated == true
        ? accessor.HttpContext.User.GetUserName()
        : "delivery-api";   // як ServiceGuards.CurrentUser у BLL
}

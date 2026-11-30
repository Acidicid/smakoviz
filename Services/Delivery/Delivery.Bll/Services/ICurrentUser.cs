namespace Delivery.Bll.Services;

/// <summary>
/// Хто виконує операцію (Лаб. 09) — з claims токена. BLL не знає про HTTP і JWT: реалізацію дає Api-шар
/// (HttpCurrentUser). Використовується для аудиту: хто оформив замовлення, хто змінив статус (OrderStatusHistory.ChangedBy).
/// </summary>
public interface ICurrentUser
{
    /// <summary>sub з токена; null — фоновий процес або сервісний виклик.</summary>
    string? UserId { get; }

    /// <summary>Ім'я для аудиту: username / preferred_username / client_id; без користувача — "delivery-api".</summary>
    string Name { get; }
}

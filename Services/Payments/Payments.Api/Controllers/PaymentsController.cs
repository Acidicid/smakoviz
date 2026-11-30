using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace Payments.Api.Controllers;

public sealed record PaymentDto(Guid Id, long OrderId, decimal Amount, string Currency, string Status,
    string CreatedBy, DateTime CreatedAt, DateTime? UpdatedAt);

public sealed record CreatePaymentRequest([Range(1, long.MaxValue)] long OrderId, [Range(0.01, 1_000_000)] decimal Amount,
    [RegularExpression("^[A-Z]{3}$")] string Currency = "UAH");

public sealed record UpdatePaymentRequest([Required, RegularExpression("^(Pending|Captured|Refunded|Failed)$")] string Status);

/// <summary>
/// Платежі (заглушка в пам'яті). Кожна дія вимагає власного дозволу resource:scope —
/// read / create / update / delete. За матрицею Keycloak (infra/keycloak) payments:* має лише admin:
/// manager, user і guest отримують 403.
/// </summary>
[ApiController]
[Route("api/payments")]
[Produces("application/json")]
public class PaymentsController(ILogger<PaymentsController> logger) : ControllerBase
{
    private static readonly ConcurrentDictionary<Guid, PaymentDto> Payments = new();

    [HttpGet]
    [RequirePermission("payments:read")]
    [ProducesResponseType<IReadOnlyList<PaymentDto>>(StatusCodes.Status200OK)]
    public IActionResult GetAll() => Ok(Payments.Values.OrderByDescending(p => p.CreatedAt).ToList());

    [HttpGet("{id:guid}")]
    [RequirePermission("payments:read")]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IActionResult GetById(Guid id)
        => Payments.TryGetValue(id, out var payment) ? Ok(payment) : NotFoundPayment(id);

    [HttpPost]
    [RequirePermission("payments:create")]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status201Created)]
    public IActionResult Create(CreatePaymentRequest request)
    {
        var payment = new PaymentDto(Guid.NewGuid(), request.OrderId, request.Amount, request.Currency, "Pending",
            User.GetUserName(), DateTime.UtcNow, null);
        Payments[payment.Id] = payment;
        // claims у бізнес-логіці: хто створив платіж — з токена, а не з тіла запиту
        logger.LogInformation("Payment {PaymentId} for order {OrderId} created by {UserName}", payment.Id, payment.OrderId, payment.CreatedBy);
        return CreatedAtAction(nameof(GetById), new { id = payment.Id }, payment);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission("payments:update")]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IActionResult Update(Guid id, UpdatePaymentRequest request)
    {
        if (!Payments.TryGetValue(id, out var payment))
            return NotFoundPayment(id);

        var updated = payment with { Status = request.Status, UpdatedAt = DateTime.UtcNow };
        Payments[id] = updated;
        logger.LogInformation("Payment {PaymentId} status {Status} set by {UserName}", id, request.Status, User.GetUserName());
        return Ok(updated);
    }

    [HttpDelete("{id:guid}")]
    [RequirePermission("payments:delete")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IActionResult Delete(Guid id)
        => Payments.TryRemove(id, out _) ? NoContent() : NotFoundPayment(id);

    private ObjectResult NotFoundPayment(Guid id)
        => Problem(statusCode: StatusCodes.Status404NotFound, title: "Payment not found", detail: $"Payment {id} not found");
}

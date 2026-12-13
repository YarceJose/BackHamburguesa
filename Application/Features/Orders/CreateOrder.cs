using Application.Abstractions;
using Application.DTOs.Orders;
using Application.Exceptions;
using Application.Features.Store;
using Application.Mediator;
using Domain.Entities;
using Domain.Enums;
using Domain.Errors;
using Domain.Interfaces;
using Domain.Services;

namespace Application.Features.Orders;

/// <summary>Transfer orders come back as AwaitingPayment: the client shows the QR and asks for the receipt.</summary>
public sealed record OrderCreatedResponse(string Code, OrderStatus Status, PaymentMethod PaymentMethod, decimal Total, int EstimatedMinutes, DateTime CreatedAt);

/// <summary>
/// A customer places an order without signing in. Their data is stored only in the order (customers are not users).
/// An optional <paramref name="IdempotencyKey"/> (the <c>Idempotency-Key</c> header) makes retries safe:
/// the same key always returns the order created the first time.
/// </summary>
public sealed record CreateOrderCommand(CreateOrderRequest Data, string? IdempotencyKey = null) : IRequest<OrderCreatedResponse>;

public sealed class CreateOrderHandler(
    IOrderRepository orders,
    IProductRepository products,
    ISectorRepository sectors,
    IStoreSettingsRepository settingsRepo,
    IPaymentAccountRepository paymentAccounts,
    StoreStatusReader statusReader,
    IOrderEvents events,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : IRequestHandler<CreateOrderCommand, OrderCreatedResponse>
{
    public async Task<OrderCreatedResponse> Handle(CreateOrderCommand cmd, CancellationToken ct)
    {
        var r = cmd.Data;
        var now = clock.GetUtcNow().UtcDateTime;
        var idempotencyKey = NormalizeIdempotencyKey(cmd.IdempotencyKey);

        // Fast path: a previous attempt already created this order.
        if (idempotencyKey is not null)
        {
            var existing = await orders.GetByIdempotencyKeyAsync(idempotencyKey, ct);
            if (existing is not null) return Respond(existing);
        }

        // Cheap read-only validation happens before taking the row lock, to keep it short.
        if (r.PaymentMethod == PaymentMethod.Transfer && (await paymentAccounts.GetAllAsync(onlyActive: true, ct)).Count == 0)
            throw new BusinessRuleException(ErrorCodes.NoPaymentAccounts, "Transfers are not available right now; pay in cash.");

        // Delivery sector: a listed one, or "Otro" with free text
        int? sectorId = null;
        string sectorName;
        if (r.SectorId is { } id)
        {
            var sector = await sectors.GetByIdAsync(id, ct);
            if (sector is null || !sector.IsActive)
                throw new NotFoundException(ErrorCodes.SectorNotFound, "The selected sector does not exist.");
            sectorId = sector.Id;
            sectorName = sector.Name;
        }
        else if (!string.IsNullOrWhiteSpace(r.OtherSector))
        {
            sectorName = r.OtherSector.Trim();
        }
        else
        {
            throw new BusinessRuleException(ErrorCodes.SectorRequired, "Choose your sector or write it.");
        }

        // Prices always come from the database, never from the client
        var lines = r.Items.GroupBy(i => i.ProductId).Select(g => (ProductId: g.Key, Quantity: g.Sum(i => i.Quantity))).ToList();
        var found = (await products.GetActiveByIdsAsync(lines.Select(l => l.ProductId).ToList(), ct)).ToDictionary(p => p.Id);
        if (found.Count != lines.Count)
            throw new NotFoundException(ErrorCodes.ProductNotFound, "One or more products are no longer available.");

        var (order, created) = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            // Re-check inside the transaction: a concurrent retry may have created it after the fast path.
            if (idempotencyKey is not null)
            {
                var existing = await orders.GetByIdempotencyKeyAsync(idempotencyKey, token);
                if (existing is not null) return (existing, false);
            }

            // Lock the singleton settings row: capacity is checked and the order inserted as one serialized unit.
            var settings = await settingsRepo.GetForUpdateAsync(token);
            switch (OrderTiming.CheckAvailability(settings, await orders.CountActiveAsync(token), now))
            {
                case OrderTiming.Availability.ClosedByAdmin:
                case OrderTiming.Availability.OutsideSchedule:
                    throw new BusinessRuleException(ErrorCodes.StoreClosed, "The store is not taking orders right now.");
                case OrderTiming.Availability.AtCapacity:
                    throw new BusinessRuleException(ErrorCodes.StoreAtCapacity, "The store has reached its order capacity.");
            }

            var estimate = OrderTiming.EstimateMinutes(settings, await orders.CountInKitchenAsync(token));

            var code = OrderCode.New();
            while (await orders.CodeExistsAsync(code, token)) code = OrderCode.New();

            var newOrder = Order.Create(code, r.CustomerName, r.CustomerPhone, sectorId, sectorName,
                lines.Select(l => (found[l.ProductId], l.Quantity)), r.PaymentMethod, r.CashAmount, estimate, now, idempotencyKey);
            await orders.AddAsync(newOrder, token);
            await orders.SaveChangesAsync(token);
            return (newOrder, true);
        }, ct);

        var response = Respond(order);
        if (created)
        {
            await events.OrderCreatedAsync(OrderResponse.From(order), ct);
            if (order.Status == OrderStatus.Received)
                await events.StoreStatusChangedAsync(await statusReader.ReadAsync(ct), ct);
        }
        return response;
    }

    private static OrderCreatedResponse Respond(Order order) =>
        new(order.Code, order.Status, order.PaymentMethod, order.Total, order.EstimatedMinutes, order.CreatedAt);

    private static string? NormalizeIdempotencyKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var key = raw.Trim();
        if (key.Length > 100)
            throw new BusinessRuleException(ErrorCodes.OrderIdempotencyKeyInvalid,
                "The Idempotency-Key header must be at most 100 characters.");
        return key;
    }
}

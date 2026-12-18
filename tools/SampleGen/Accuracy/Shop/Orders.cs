using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Orders;

internal sealed record Coupon(string Code, decimal Percent);

internal sealed record OrderLine(string Sku, int Quantity, decimal Price);

internal sealed record Order(int Id, string? Currency, List<OrderLine> Lines)
{
    public string Status { get; set; } = "Draft";

    public DateTime? PaidAt { get; set; }
}

internal sealed class CouponService
{
    private readonly Dictionary<string, Coupon> _coupons = new() { ["SPRING10"] = new("SPRING10", 10) };

    public Coupon? Find(string code) => _coupons.GetValueOrDefault(code);

    public decimal Discount(string code, decimal total) => total * Find(code)!.Percent / 100;
}

internal sealed class OrderTotals
{
    public decimal AveragePrice(Order order) => order.Lines.Sum(l => l.Price * l.Quantity) / order.Lines.Sum(l => l.Quantity);

    public string Highest(Order order) => order.Lines.OrderByDescending(l => l.Price).First().Sku;

    public int LoyaltyPoints(decimal total) => checked((int)(total * 100_000));
}

internal sealed class OrderRepository
{
    private readonly List<Order> _orders =
    [
        new(1042, "EUR", [new("MUG-1", 2, 9.5m)]),
        new(1043, null, [new("CAP-7", 1, 19m)]),
        new(1044, "EUR", []),
        new(1045, "EUR", [new("MUG-1", 1, 9.5m), new("MUG-1", 3, 9.5m)]),
        new(1046, "EUR", [new("PEN-2", 1, 2m)]),
        new(1046, "EUR", [new("PEN-2", 1, 2m)]),
        new(1047, "EUR", [new("BAG-3", 1, 49m)]) { Status = "Shipped" },
        new(1048, "EUR", [new("BAG-3", 1, 49m)]) { Status = "Paid" },
    ];

    public Order Get(int id) => _orders.Single(o => o.Id == id);

    public Order? Find(int id) => _orders.Find(o => o.Id == id);

    public IEnumerable<Order> All => _orders;
}

internal sealed class OrderService(OrderRepository orders)
{
    public void Cancel(int id)
    {
        var order = orders.Get(id);
        if (order.Status == "Shipped")
        {
            throw new InvalidOperationException($"Order {id} cannot be cancelled: its status is Shipped.");
        }

        order.Status = "Cancelled";
    }

    public string Receipt(int id) => $"{id} paid on {orders.Get(id).PaidAt!.Value:d}";

    public string Label(int id) => orders.Get(id).Currency!.ToUpperInvariant();

    public Dictionary<string, int> Picking(int id) => orders.Get(id).Lines.ToDictionary(l => l.Sku, l => l.Quantity);

    public void RemoveEmptyLines(Order order)
    {
        foreach (var line in order.Lines)
        {
            if (line.Quantity == 0)
            {
                order.Lines.Remove(line);
            }
        }
    }

    public void SetQuantity(string sku, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        _ = sku;
    }

    public string Page(int page, int size) => string.Join(",", orders.All.ToList().GetRange(page * size, size).Select(o => o.Id));

    public int ParseNumber(string number) => int.Parse(number[4..]);
}

internal sealed class OrderStateMachine
{
    private static readonly Dictionary<string, string[]> Next = new() { ["Draft"] = ["Paid"], ["Paid"] = ["Shipped"], ["Shipped"] = ["Delivered"] };

    public void Move(Order order, string to)
    {
        if (!Next[order.Status].Contains(to))
        {
            throw new InvalidOperationException($"Transition {order.Status} -> {to} is not allowed.");
        }

        order.Status = to;
    }
}

internal static class OrderEndpoints
{
    private const string Api = "Shop.Orders.OrdersController";

    public static IEnumerable<Problem> Map()
    {
        var orders = new OrderRepository();
        var service = new OrderService(orders);
        return
        [
            new("order-unknown-coupon", Medium, Crash, false,
                "Discount uses the result of Find without a null check, and Find returns null for a coupon code that does not exist (SUMMER25).",
                log =>
                {
                    log.Info(Api, "Applying coupon {Code} to order {OrderId}", "SUMMER25", 1042);
                    log.Handle(Api, "POST /orders/{OrderId}/coupon failed", () => new CouponService().Discount("SUMMER25", 19m), 1042);
                }),
            new("order-empty-average", Medium, Crash, true,
                "The order has no lines, so the sum of quantities is zero and AveragePrice divides by zero.",
                log =>
                {
                    log.Info(Api, "Order {OrderId} loaded with {LineCount} lines", 1044, 0);
                    log.Handle(Api, "GET /orders/{OrderId}/average failed", () => new OrderTotals().AveragePrice(orders.Get(1044)), 1044);
                }),
            new("order-empty-highest", Medium, Crash, true,
                "First() is called on the lines of an order that has none.",
                log => log.Handle(Api, "GET /orders/{OrderId}/highest failed", () => new OrderTotals().Highest(orders.Get(1044)), 1044)),
            new("order-duplicate-id", Medium, Crash, true,
                "Two orders have the id 1046, and Get uses Single, which throws when there is more than one match.",
                log => log.Handle(Api, "GET /orders/{OrderId} failed", () => orders.Get(1046), 1046)),
            new("order-missing-id", Medium, Crash, true,
                "There is no order 9999, and Get uses Single, which throws instead of returning not found.",
                log => log.Handle(Api, "GET /orders/{OrderId} failed", () => orders.Get(9999), 9999)),
            new("order-cancel-shipped", Easy, Expected, true,
                "The order was already shipped, and the code deliberately refuses to cancel a shipped order.",
                log => log.Optional(Api, "Cancel refused for order {OrderId}", () => service.Cancel(1047), 1047)),
            new("order-receipt-unpaid", Hard, Crash, false,
                "PaidAt is null because the order has status Paid but the payment date was never set; Receipt reads .Value without checking.",
                log =>
                {
                    log.Info(Api, "Order {OrderId} has status {Status}", 1048, orders.Get(1048).Status);
                    log.Handle(Api, "GET /orders/{OrderId}/receipt failed", () => service.Receipt(1048), 1048);
                }),
            new("order-null-currency", Medium, Crash, false,
                "The order's Currency is null, and Label calls ToUpperInvariant on it without checking.",
                log => log.Handle(Api, "GET /orders/{OrderId}/label failed", () => service.Label(1043), 1043)),
            new("order-duplicate-sku", Medium, Crash, true,
                "The order has two lines with the same SKU MUG-1, and Picking builds a dictionary keyed by SKU with ToDictionary.",
                log => log.Handle(Api, "GET /orders/{OrderId}/picking failed", () => service.Picking(1045), 1045)),
            new("order-remove-while-looping", Medium, Crash, true,
                "RemoveEmptyLines removes a line from the list while a foreach is looping over the same list.",
                log => log.Handle(Api, "POST /orders/{OrderId}/cleanup failed",
                    () => service.RemoveEmptyLines(new(1050, "EUR", [new("MUG-1", 0, 9.5m), new("CAP-7", 1, 19m)])), 1050)),
            new("order-negative-quantity", Easy, Crash, true,
                "The request asked for a quantity of -3, and SetQuantity accepts only positive numbers.",
                log => log.Handle(Api, "PUT /orders/{OrderId}/lines/{Sku} failed", () => service.SetQuantity("MUG-1", -3), 1042, "MUG-1")),
            new("order-page-too-far", Medium, Crash, false,
                "The page requested lies beyond the end of the list: page 5 of size 20 starts at 100, but there are only 8 orders, and GetRange does not clamp.",
                log => log.Handle(Api, "GET /orders?page={Page}&size={Size} failed", () => service.Page(5, 20), 5, 20)),
            new("order-number-prefix", Easy, Crash, true,
                "ParseNumber skips four characters of the order number and parses the rest as an integer, but the rest is '10A7', which contains a letter.",
                log => log.Handle(Api, "GET /orders/by-number/{Number} failed", () => service.ParseNumber("ORD-10A7"), "ORD-10A7")),
            new("order-number-short", Medium, Crash, true,
                "The order number '77' is shorter than the four-character prefix that ParseNumber cuts off.",
                log => log.Handle(Api, "GET /orders/by-number/{Number} failed", () => service.ParseNumber("77"), "77")),
            new("order-loyalty-overflow", Medium, Crash, true,
                "The points for a large total do not fit in an int: 48,000 times 100,000 is 4.8 billion, and the conversion is checked.",
                log =>
                {
                    log.Info(Api, "Computing loyalty points for order {OrderId}, total {Total}", 1061, 48000m);
                    log.Handle(Api, "Loyalty points for order {OrderId} failed", () => new OrderTotals().LoyaltyPoints(48000m), 1061);
                }),
            new("order-transition-skipped", Easy, Crash, true,
                "The code tried to move a draft order straight to Shipped; only Draft to Paid is allowed.",
                log => log.Handle(Api, "POST /orders/{OrderId}/ship failed", () => new OrderStateMachine().Move(new(1070, "EUR", []), "Shipped"), 1070)),
            new("order-unknown-status", Medium, Crash, true,
                "The order's status 'OnHold' has no entry in the transition table, so the dictionary lookup in Move throws.",
                log => log.Handle(Api, "POST /orders/{OrderId}/ship failed",
                    () => new OrderStateMachine().Move(new(1071, "EUR", []) { Status = "OnHold" }, "Shipped"), 1071)),
            new("order-minimum-not-reached", Easy, Expected, true,
                "The order total 4.50 is below the minimum order value of 10.00, so the shop refuses it on purpose.",
                log => log.Warn(Api, null, "Order {OrderId} refused: total {Total} is below the minimum order value {Minimum}", 1072, 4.50m, 10.00m)),
            new("order-stock-reserved-late", Hard, Handled, true,
                "The reservation for the order had expired after 15 minutes because the customer paid after 22 minutes, so the stock was released and the order went to the backorder list.",
                log =>
                {
                    log.Info("Shop.Orders.ReservationService", "Reserved stock for order {OrderId} for {Minutes} minutes", 1073, 15);
                    log.Info("Shop.Orders.ReservationService", "Order {OrderId} was paid {Minutes} minutes after the reservation", 1073, 22);
                    log.Warn("Shop.Orders.ReservationService", null, "No reserved stock for order {OrderId}, moved to backorder", 1073);
                }),
            new("order-total-mismatch", Hard, Handled, false,
                "The client computed the total without the shipping cost that the server adds; the log shows only that the two totals differ.",
                log => log.Warn(Api, null, "Order {OrderId}: client total {ClientTotal} differs from server total {ServerTotal}, using the server's", 1074, 59.00m, 63.90m)),
        ];
    }
}

namespace SampleApp.Orders;

public sealed record Customer(string Name, decimal Discount);

public sealed record Order(int Id, decimal Subtotal, Customer? Customer);

public sealed class OrderService
{
    // Guest orders have no customer: this throws a real NullReferenceException.
    public decimal CalculateTotal(Order order) => order.Subtotal * (1 - order.Customer!.Discount);
}

public sealed class OrdersController(OrderService orders, ISampleLog log)
{
    private const string Category = "SampleApp.Orders.OrdersController";

    public void GetTotal(Order order)
    {
        log.Info(Categories.Hosting, "Request starting HTTP/1.1 GET /api/orders/{OrderId}/total", order.Id);
        if (order.Customer is null)
        {
            log.Warn("SampleApp.Orders.CustomerRepository", null, "Customer lookup returned no rows for order {OrderId}", order.Id);
        }

        try
        {
            var total = orders.CalculateTotal(order);
            log.Info(Category, "Order {OrderId} total is {Total}", order.Id, total);
        }
        catch (Exception ex)
        {
            log.Error(Category, ex, "Calculating the total for order {OrderId} failed", order.Id);
        }
    }
}

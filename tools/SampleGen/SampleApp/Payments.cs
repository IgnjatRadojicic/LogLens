using System.Net;

namespace SampleApp.Payments;

public sealed class PaymentClient
{
    public async Task<string> CaptureAsync(int orderId)
    {
        await Task.Yield();
        // Real HttpRequestException from System.Net.Http, as a payment API rejecting the capture would give.
        using var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
        response.EnsureSuccessStatusCode();
        return $"capture-{orderId}";
    }
}

public sealed class CheckoutService(PaymentClient payments)
{
    public async Task SubmitAsync(int orderId)
    {
        await Task.Yield();
        await payments.CaptureAsync(orderId);
    }
}

public sealed class CheckoutController(CheckoutService checkout, ISampleLog log)
{
    public void Submit(int orderId)
    {
        log.Info(Categories.Hosting, "Request starting HTTP/1.1 POST /api/checkout/{OrderId}", orderId);
        try
        {
            checkout.SubmitAsync(orderId).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.Error("SampleApp.Payments.CheckoutController", ex, "Payment capture failed for order {OrderId}", orderId);
        }
    }
}

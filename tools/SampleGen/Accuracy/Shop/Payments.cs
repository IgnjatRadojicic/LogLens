using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Payments;

internal sealed record ChargeReply(string? Id, decimal Amount, string Status);

/// <summary>A payment provider that answers as told, or cannot be reached.</summary>
internal sealed class GatewayClient(HttpStatusCode status, string body = "{}", Exception? failure = null)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public ChargeReply Charge(int orderId)
    {
        using var response = Send($"/v1/charges/{orderId}");
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<ChargeReply>(response.Content.ReadAsStringAsync().Result, Web)!;
    }

    private HttpResponseMessage Send(string path) =>
        failure is not null ? throw failure : new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = new(HttpMethod.Post, path) };
}

internal sealed class PaymentService(GatewayClient gateway)
{
    private readonly Dictionary<int, string> _charges = [];

    public void Pay(int orderId) => _charges.Add(orderId, gateway.Charge(orderId).Id!.Trim());

    public void Refund(int orderId, decimal paid, decimal amount)
    {
        if (amount > paid)
        {
            throw new InvalidOperationException($"Refund of {amount} exceeds the captured amount {paid} for order {orderId}.");
        }
    }

    public string ChargeOf(int orderId) => _charges[orderId];

    public decimal Fee(string method) => method switch
    {
        "card" => 0.25m,
        "sepa" => 0.10m,
        _ => throw new NotSupportedException($"Payment method '{method}' has no fee rule."),
    };

    public string Mask(string cardNumber) => new string('*', 12) + cardNumber.Substring(12, 4);

    public Guid Reference(string text) => Guid.Parse(text);
}

internal sealed class CircuitBreaker(int limit)
{
    private int _failures;

    public void Failed() => _failures++;

    public void Enter()
    {
        if (_failures >= limit)
        {
            throw new InvalidOperationException("The circuit is open: calls to payments.example.com are blocked for 30 seconds.");
        }
    }
}

internal static class PaymentEndpoints
{
    private const string Api = "Shop.Payments.PaymentsController";
    private const string Gateway = "Shop.Payments.GatewayClient";

    private static void Pay(ISampleLog log, int orderId, GatewayClient gateway) =>
        log.Handle(Api, "Payment for order {OrderId} failed", () => new PaymentService(gateway).Pay(orderId), orderId);

    public static IEnumerable<Problem> Map() =>
    [
        new("pay-connection-refused", Easy, Crash, true, "Nothing accepts connections at payments.example.com:443: the payment provider's server (or a proxy in front of it) is down or blocked.",
            log => Pay(log, 2001, new(default, failure: new HttpRequestException("Connection refused (payments.example.com:443)", new SocketException((int)SocketError.ConnectionRefused))))),
        new("pay-unknown-host", Easy, Crash, true, "The host name payment.exmaple.com does not resolve in DNS; it is misspelled in the configured address.",
            log => Pay(log, 2002, new(default, failure: new HttpRequestException("No such host is known. (payment.exmaple.com:443)", new SocketException((int)SocketError.HostNotFound))))),
        new("pay-unauthorized", Medium, Crash, true, "The provider rejected the API key: the test key sk_test_ is used against the live address.",
            log =>
            {
                log.Info(Gateway, "Order {OrderId}: calling {BaseAddress} with key {Key}", 2003, "https://live.payments.example.com", "sk_test_****81");
                Pay(log, 2003, new(HttpStatusCode.Unauthorized));
            }),
        new("pay-rate-limited", Medium, Crash, true, "The app sent more requests than the provider allows and got 429 Too Many Requests; the code neither waits nor retries.",
            log => Pay(log, 2004, new(HttpStatusCode.TooManyRequests))),
        new("pay-provider-500", Medium, Crash, true, "The payment provider itself failed with an internal server error; the cause is on its side.",
            log => Pay(log, 2005, new(HttpStatusCode.InternalServerError))),
        new("pay-timeout", Medium, Crash, true, "The payment provider did not answer within the HttpClient timeout of 10 seconds.",
            log => Pay(log, 2006, new(default, failure: new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 10 seconds elapsing.", new TimeoutException("A task was canceled."))))),
        new("pay-certificate-expired", Medium, Crash, true, "The TLS certificate of the payment provider's server is expired (NotTimeValid), so the secure connection is refused.",
            log => Pay(log, 2007, new(default, failure: new HttpRequestException("The SSL connection could not be established, see inner exception.",
                new System.Security.Authentication.AuthenticationException("The remote certificate is invalid because of errors in the certificate chain: NotTimeValid"))))),
        new("pay-html-instead-of-json", Hard, Crash, true, "The gateway address answered with an HTML page (it starts with '<') instead of JSON, so reading the reply as JSON fails.",
            log => Pay(log, 2008, new(HttpStatusCode.OK, "<html><body>Maintenance</body></html>"))),
        new("pay-amount-as-text", Medium, Crash, true, "The provider sent the amount as text with a currency ('19.00 EUR') where the code expects a number.",
            log => Pay(log, 2009, new(HttpStatusCode.OK, """{"id":"ch_1","amount":"19.00 EUR","status":"ok"}"""))),
        new("pay-empty-reply", Medium, Crash, true, "The provider answered with success but an empty body, so there is no JSON to read.",
            log => Pay(log, 2010, new(HttpStatusCode.OK, ""))),
        new("pay-no-charge-id", Hard, Crash, false, "The provider's reply had no id because the charge was still pending; Pay calls Trim on the missing id.",
            log => Pay(log, 2011, new(HttpStatusCode.OK, """{"amount":19.00,"status":"pending"}"""))),
        new("pay-charged-twice", Medium, Crash, true, "Pay ran twice for the same order: the first charge was already stored under 2012, and Add does not allow a second entry.",
            log =>
            {
                var service = new PaymentService(new(HttpStatusCode.OK, """{"id":"ch_2","amount":19.00,"status":"ok"}"""));
                service.Pay(2012);
                log.Info(Api, "Order {OrderId} charged", 2012);
                log.Handle(Api, "Payment for order {OrderId} failed", () => service.Pay(2012), 2012);
            }),
        new("pay-refund-too-high", Easy, Expected, true, "The refund of 80.00 is higher than the 59.00 captured for the order, and the code refuses that on purpose.",
            log => log.Optional(Api, "Refund for order {OrderId} refused", () => new PaymentService(new(default)).Refund(2013, 59.00m, 80.00m), 2013)),
        new("pay-charge-not-stored", Hard, Crash, false, "No charge is stored for the order: charges live only in memory in PaymentService, and the service was created anew after the payment.",
            log =>
            {
                log.Info(Api, "Refund requested for order {OrderId}", 2014);
                log.Handle(Api, "Refund for order {OrderId} failed", () => new PaymentService(new(default)).ChargeOf(2014), 2014);
            }),
        new("pay-unknown-method", Easy, Crash, true, "Fee has rules only for card and sepa; the customer paid with 'klarna'.",
            log => log.Handle(Api, "Fee for order {OrderId} failed", () => new PaymentService(new(default)).Fee("klarna"), 2015)),
        new("pay-mask-short-card", Medium, Crash, false, "The card number has only 15 digits (American Express), and Mask always takes characters 13 to 16.",
            log => log.Handle(Api, "Receipt for order {OrderId} failed", () => new PaymentService(new(default)).Mask("371449635398431"), 2016)),
        new("pay-bad-reference", Easy, Crash, true, "The payment reference is not a valid GUID, and Reference parses it with Guid.Parse.",
            log => log.Handle(Api, "GET /payments/{Reference} failed", () => new PaymentService(new(default)).Reference("PAY-2017"), "PAY-2017")),
        new("pay-circuit-open", Medium, Crash, true, "Five calls to the payment provider failed in a row, so the circuit breaker blocks further calls for 30 seconds; the provider's failures are the real problem.",
            log =>
            {
                var breaker = new CircuitBreaker(5);
                for (var i = 0; i < 5; i++)
                {
                    breaker.Failed();
                }

                log.Info(Gateway, "Order {OrderId}: call to {Host} failed with {Status}, failure {Number} in a row", 2018, "payments.example.com", 503, 5);
                log.Handle(Api, "Payment for order {OrderId} at {Host} failed", breaker.Enter, 2018, "payments.example.com");
            }),
        new("pay-card-declined", Easy, Expected, true, "The customer's bank declined the card for insufficient funds; the app works as intended.",
            log => log.Warn(Api, null, "Card for order {OrderId} declined by the issuer: {Reason}", 2019, "insufficient_funds")),
        new("pay-webhook-late", Hard, Handled, true, "The provider's webhook for the payment arrived after the order had been cancelled for not being paid within 30 minutes, so the payment has no open order.",
            log =>
            {
                log.Info(Api, "Order {OrderId} cancelled: not paid within {Minutes} minutes", 2020, 30);
                log.Warn(Api, null, "Webhook payment.succeeded for order {OrderId} ignored: order is not open", 2020);
            }),
    ];
}

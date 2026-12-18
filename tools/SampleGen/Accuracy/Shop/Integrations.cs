using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Integrations;

internal enum ParcelState
{
    Created,
    Delivered,
}

internal sealed record Parcel(string Number, ParcelState State, double? Weight, Address? Address);

internal sealed record Address(string City, string Country);

internal sealed record Rate(string Country, decimal Price);

/// <summary>A shipping company's API that gives the answers it is told to.</summary>
internal sealed class CarrierClient(HttpStatusCode status, string body)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public T Get<T>(string path)
    {
        using var response = new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = new(HttpMethod.Get, path) };
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GET {path} returned {(int)status} ({response.ReasonPhrase}): {body}", null, status);
        }

        return JsonSerializer.Deserialize<T>(body, Web)!;
    }
}

internal sealed class ShippingService(CarrierClient carrier)
{
    public string City(string parcel) => carrier.Get<Parcel>($"/parcels/{parcel}").Address!.City;

    public double Weight(string parcel) => carrier.Get<Parcel>($"/parcels/{parcel}").Weight!.Value;

    public Parcel Parcel(string parcel) => carrier.Get<Parcel>($"/parcels/{parcel}");

    public Rate[] Rates() => carrier.Get<Rate[]>("/rates");

    public decimal Price(string country) => Rates().Single(r => r.Country == country).Price;

    public Rate Cheapest() => Rates().MinBy(r => r.Price) ?? throw new InvalidOperationException("The carrier returned no rates.");
}

internal sealed class WebhookReceiver(string secret)
{
    public void Verify(string body, string signature)
    {
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));
        if (expected != signature)
        {
            throw new CryptographicException("The webhook signature does not match the body.");
        }
    }

    public void CheckAge(DateTimeOffset sent, DateTimeOffset now)
    {
        if (now - sent > TimeSpan.FromMinutes(5))
        {
            throw new InvalidOperationException($"The webhook is {(now - sent).TotalMinutes:0} minutes old; the limit is 5 minutes.");
        }
    }
}

internal sealed class Transport(Exception failure)
{
    public void Call() => throw failure;
}

internal static class IntegrationEndpoints
{
    private const string Shipping = "Shop.Integrations.ShippingService";
    private const string Hooks = "Shop.Integrations.WebhookReceiver";

    private static ShippingService Carrier(string body, HttpStatusCode status = HttpStatusCode.OK) => new(new(status, body));

    public static IEnumerable<Problem> Map() =>
    [
        new("ship-no-address", Hard, Crash, false, "The carrier's answer has no address because the parcel is kept at a pickup point, and City reads the address without checking.",
            log => log.Handle(Shipping, "Tracking parcel {Parcel} failed", () => Carrier("""{"number":"P7001","state":"Created"}""").City("P7001"), 7001)),
        new("ship-no-weight", Medium, Crash, true, "The carrier sent no weight for the parcel, and Weight takes the value of an empty nullable.",
            log =>
            {
                log.Info(Shipping, "Parcel {Parcel}: the carrier has not weighed it yet", 7002);
                log.Handle(Shipping, "Reading the weight of parcel {Parcel} failed", () => Carrier("""{"number":"P7002","state":"Created"}""").Weight("P7002"), 7002);
            }),
        new("ship-new-state", Medium, Crash, true, "The carrier sends the state 'ReturnedToSender', which the enum ParcelState does not know.",
            log =>
            {
                log.Info(Shipping, "Parcel {Parcel}: carrier state {State}", 7003, "ReturnedToSender");
                log.Handle(Shipping, "Tracking parcel {Parcel} failed", () => Carrier("""{"number":"P7003","state":"ReturnedToSender"}""").Parcel("P7003"), 7003);
            }),
        new("ship-object-not-list", Hard, Crash, true, "The carrier now wraps the rates in an object, such as {\"items\": [...]}, where the code expects a plain list.",
            log => log.Handle(Shipping, "Loading the rates failed", () => Carrier("""{"items":[]}""").Rates())),
        new("ship-parcel-unknown", Medium, Crash, true, "The carrier does not know the parcel number P7005.",
            log => log.Handle(Shipping, "Tracking parcel {Parcel} failed", () => Carrier("parcel not found", HttpStatusCode.NotFound).Parcel("P7005"), 7005)),
        new("ship-bad-postcode", Medium, Crash, true, "The carrier refused the request because the postcode '1100' does not have the 5 digits it requires for this country.",
            log => log.Handle(Shipping, "Creating parcel {Parcel} failed",
                () => Carrier("""{"error":"postcode '1100' must have 5 digits for RS"}""", HttpStatusCode.UnprocessableEntity).Parcel("P7006"), 7006)),
        new("ship-forbidden", Medium, Crash, true, "The API key is valid but lacks the permission (scope) labels:write.",
            log => log.Handle(Shipping, "Creating the label for parcel {Parcel} failed",
                () => Carrier("""{"error":"scope labels:write required"}""", HttpStatusCode.Forbidden).Parcel("P7007"), 7007)),
        new("ship-maintenance", Easy, Crash, true, "The carrier's API is down for planned maintenance until 04:00.",
            log => log.Handle(Shipping, "Tracking parcel {Parcel} failed",
                () => Carrier("planned maintenance until 04:00", HttpStatusCode.ServiceUnavailable).Parcel("P7008"), 7008)),
        new("ship-old-version", Medium, Crash, true, "The carrier switched off version 1 of its API, and the app still calls it.",
            log => log.Handle(Shipping, "Loading the rates failed", () => Carrier("API v1 was retired on 2026-12-01, use /v2", HttpStatusCode.Gone).Rates())),
        new("ship-two-rates", Medium, Crash, true, "The carrier lists two rates for Serbia (RS), and Price uses Single, which accepts exactly one.",
            log =>
            {
                log.Info(Shipping, "Quote {QuoteId}: the carrier returned {Count} rates for {Country}", 7010, 2, "RS");
                log.Handle(Shipping, "Quote {QuoteId} for {Country} failed", () => Carrier("""[{"country":"RS","price":5},{"country":"RS","price":9}]""").Price("RS"), 7010, "RS");
            }),
        new("ship-country-not-served", Medium, Crash, true, "The carrier has no rate for Iceland (IS), and Price uses Single, which throws when nothing matches.",
            log => log.Handle(Shipping, "Quote {QuoteId} for {Country} failed", () => Carrier("""[{"country":"RS","price":5}]""").Price("IS"), 7011, "IS")),
        new("ship-no-rates", Easy, Crash, true, "The carrier returned an empty list of rates.",
            log => log.Handle(Shipping, "Quote {QuoteId} failed", () => Carrier("[]").Cheapest(), 7012)),
        new("hook-wrong-secret", Hard, Crash, true, "The signature was made with another secret: the provider's secret was changed this morning, and the app still uses the old one.",
            log =>
            {
                log.Info(Hooks, "Webhook {WebhookId} is signed with secret version {Sent}, configured is version {Configured}", 7013, 4, 3);
                log.Handle(Hooks, "Webhook {WebhookId} rejected", () => new WebhookReceiver("old").Verify("{}", "ab12"), 7013);
            }),
        new("hook-too-old", Medium, Expected, true, "The webhook was sent 48 minutes ago, and the app refuses those older than 5 minutes to prevent replays.",
            log => log.Optional(Hooks, "Webhook {WebhookId} refused",
                () => new WebhookReceiver("s").CheckAge(new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero), new(2026, 12, 18, 9, 48, 0, TimeSpan.Zero)), 7014)),
        new("net-reset", Medium, Crash, true, "The other side closed the connection in the middle of the answer.",
            log => log.Handle(Shipping, "Downloading label {LabelId} failed",
                () => new Transport(new HttpRequestException("Error while copying content to a stream.", new IOException("Unable to read data from the transport connection.", new SocketException((int)SocketError.ConnectionReset)))).Call(), 7015)),
        new("net-no-route", Easy, Crash, true, "There is no network path from this server to 10.20.0.7.",
            log => log.Handle(Shipping, "Calling the warehouse for parcel {Parcel} failed",
                () => new Transport(new HttpRequestException("A socket operation was attempted to an unreachable network. (10.20.0.7:8443)", new SocketException((int)SocketError.NetworkUnreachable))).Call(), 7016)),
        new("net-name-mismatch", Medium, Crash, true, "The server's certificate is issued for another host name than the one called.",
            log => log.Handle(Shipping, "Calling the warehouse for parcel {Parcel} failed",
                () => new Transport(new HttpRequestException("The SSL connection could not be established, see inner exception.",
                    new System.Security.Authentication.AuthenticationException("The remote certificate is invalid according to the validation procedure: RemoteCertificateNameMismatch"))).Call(), 7017)),
        new("net-proxy-login", Hard, Crash, true, "The company proxy between the app and the internet wants a login (407), which the app does not send; the carrier itself was never reached.",
            log => log.Handle(Shipping, "Tracking parcel {Parcel} failed",
                () => new Transport(new HttpRequestException("The proxy tunnel request to proxy 'http://proxy.corp:3128/' failed with status code '407'.")).Call(), 7018)),
        new("ship-fallback-carrier", Medium, Handled, true, "The first carrier did not answer within 3 seconds, so the parcel was booked with the second one.",
            log =>
            {
                log.Info(Shipping, "Parcel {Parcel}: no answer from {Carrier} within {Seconds} s", 7019, "FastShip", 3);
                log.Warn(Shipping, null, "Parcel {Parcel} booked with the second carrier {Carrier}", 7019, "PostEU");
            }),
        new("ship-address-corrected", Medium, Expected, true, "The carrier's address check found that the postcode belongs to Novi Sad and corrected the city, as that check is meant to do.",
            log => log.Warn(Shipping, null, "Address of parcel {Parcel} corrected by the address check: city '{Old}' does not match postcode {Postcode}, using '{New}'", 7020, "Beograd", "21000", "Novi Sad")),
    ];
}

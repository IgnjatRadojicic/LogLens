using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Startup;

internal interface IClock;

internal sealed class SystemClock : IClock;

internal interface IPriceList;

internal sealed class PriceList(IClock clock) : IPriceList
{
    public IClock Clock { get; } = clock;
}

internal sealed class CartService(IPriceList prices)
{
    public IPriceList Prices { get; } = prices;
}

internal sealed class RequestContext;

internal sealed class AuditLog(RequestContext context)
{
    public RequestContext Context { get; } = context;
}

internal sealed class Ping(Pong pong)
{
    public Pong Pong { get; } = pong;
}

internal sealed class Pong(Ping ping)
{
    public Ping Ping { get; } = ping;
}

internal sealed class Settings(Dictionary<string, string> values)
{
    public string Get(string name) =>
        values.TryGetValue(name, out var value) ? value : throw new InvalidOperationException($"The setting '{name}' is missing.");

    public int Number(string name) => int.Parse(Get(name));

    public Uri Address(string name) => new(Get(name));

    public string FromEnvironment(string name) => values.GetValueOrDefault(name)!.Trim();

    public static JsonElement Read(string json) => JsonDocument.Parse(json).RootElement;

    public void CheckRange(string name, int min, int max)
    {
        if (Number(name) < min || Number(name) > max)
        {
            throw new InvalidOperationException($"The setting '{name}' must be between {min} and {max}, but it is {Number(name)}.");
        }
    }
}

internal sealed class Server
{
    public void Listen(int port, Exception failure) => throw new IOException($"Failed to bind to address http://0.0.0.0:{port}.", failure);

    public void LoadPlugin(string name) => System.Reflection.Assembly.Load(name);

    public object Create(string typeName) => Activator.CreateInstance(Type.GetType(typeName, throwOnError: true)!)!;
}

internal sealed class FeatureFlags(Dictionary<string, bool> flags)
{
    public bool IsOn(string name) => flags[name];
}

internal static class StartupTasks
{
    private const string Host = "Shop.Startup.Server";
    private const string Config = "Shop.Startup.Settings";

    private static ServiceProvider Services(Action<IServiceCollection> add, bool validateScopes = false)
    {
        var services = new ServiceCollection();
        add(services);
        return services.BuildServiceProvider(validateScopes);
    }

    private static Settings With(string name, string value) => new(new() { [name] = value });

    public static IEnumerable<Problem> Map()
    {
        var empty = new Settings([]);
        var server = new Server();
        return
        [
            new("start-service-not-registered", Easy, Crash, true, "IPriceList is not registered in dependency injection, and CartService needs it.",
                log => log.Handle(Host, "Creating the cart failed", () => Services(s => s.AddTransient<CartService>()).GetRequiredService<CartService>())),
            new("start-nested-dependency", Medium, Crash, true, "PriceList is registered, but the IClock it needs is not.",
                log => log.Handle(Host, "Creating the cart failed",
                    () => Services(s => s.AddTransient<CartService>().AddTransient<IPriceList, PriceList>()).GetRequiredService<CartService>())),
            new("start-scoped-in-singleton", Hard, Crash, true, "AuditLog is a singleton but takes the scoped RequestContext, which lives for one request only.",
                log => log.Handle(Host, "Creating the audit log failed",
                    () => Services(s => s.AddSingleton<AuditLog>().AddScoped<RequestContext>(), validateScopes: true).GetRequiredService<AuditLog>())),
            new("start-circular", Medium, Crash, true, "Ping needs Pong and Pong needs Ping, so neither can be created first.",
                log => log.Handle(Host, "Starting the health check failed", () => Services(s => s.AddTransient<Ping>().AddTransient<Pong>()).GetRequiredService<Ping>())),
            new("start-setting-missing", Easy, Crash, true, "The setting ConnectionStrings:Shop is not configured.",
                log => log.Handle(Config, "Application startup failed", () => empty.Get("ConnectionStrings:Shop"))),
            new("start-number-with-unit", Medium, Crash, true, "The setting Http:TimeoutSeconds is '30s', and Number parses a plain number without a unit.",
                log =>
                {
                    log.Info(Config, "Server {ServerId}: Http:TimeoutSeconds = {Value}", 6001, "30s");
                    log.Handle(Config, "Startup of server {ServerId} failed", () => With("Http:TimeoutSeconds", "30s").Number("Http:TimeoutSeconds"), 6001);
                }),
            new("start-address-without-scheme", Hard, Crash, true, "The address is configured as 'catalog.internal/api' without http:// or https:// in front.",
                log =>
                {
                    log.Info(Config, "Server {ServerId}: Catalog:Url = {Value}", 6002, "catalog.internal/api");
                    log.Handle(Config, "Startup of server {ServerId} failed", () => With("Catalog:Url", "catalog.internal/api").Address("Catalog:Url"), 6002);
                }),
            new("start-environment-variable", Medium, Crash, false, "The environment variable SHOP_REGION is not set, and FromEnvironment trims the missing value.",
                log => log.Handle(Config, "Application startup failed", () => empty.FromEnvironment("SHOP_REGION"))),
            new("start-json-comma", Medium, Crash, true, "The settings file has a comma after the last property, which JSON does not allow.",
                log => log.Handle(Config, "Reading appsettings.json failed", () => Settings.Read("{\n  \"Port\": 8080,\n}"))),
            new("start-json-backslash", Hard, Crash, true, "A Windows path in the settings file has single backslashes (C:\\data); in JSON they must be doubled.",
                log => log.Handle(Config, "Reading appsettings.json failed", () => Settings.Read("{\"Folder\": \"C:\\data\"}"))),
            new("start-out-of-range", Easy, Crash, true, "Pool:Size is 500, and the app allows 1 to 200.",
                log => log.Handle(Config, "Application startup failed", () => With("Pool:Size", "500").CheckRange("Pool:Size", 1, 200))),
            new("start-port-in-use", Easy, Crash, true, "Another program already uses port 8080.",
                log => log.Handle(Host, "Application startup failed", () => server.Listen(8080, new SocketException((int)SocketError.AddressAlreadyInUse)))),
            new("start-port-denied", Medium, Crash, true, "The app may not use port 80: ports below 1024 need extra rights, or the port is reserved.",
                log => log.Handle(Host, "Application startup failed", () => server.Listen(80, new SocketException((int)SocketError.AccessDenied)))),
            new("start-assembly-missing", Medium, Crash, true, "The file Shop.Plugins.Loyalty.dll was not deployed with the app.",
                log => log.Handle(Host, "Loading the plugins failed", () => server.LoadPlugin("Shop.Plugins.Loyalty, Version=2.1.0.0"))),
            new("start-type-renamed", Medium, Crash, true, "The configured class Shop.Startup.UtcClock does not exist (any more) in the app.",
                log => log.Handle(Host, "Creating the configured clock failed", () => server.Create("Shop.Startup.UtcClock"))),
            new("start-no-empty-constructor", Hard, Crash, true, "PriceList has only a constructor that takes an IClock, and Create can only use one without parameters.",
                log => log.Handle(Host, "Creating the configured price list failed", () => server.Create("Shop.Startup.PriceList"))),
            new("start-unknown-flag", Medium, Crash, true, "The feature flag 'new-checkout' is not defined, and IsOn reads it without a default.",
                log => log.Handle(Config, "Reading the feature flags failed", () => new FeatureFlags(new() { ["dark-mode"] = true }).IsOn("new-checkout"))),
            new("start-development-mode", Medium, Handled, true, "ASPNETCORE_ENVIRONMENT is set to Development on the production server, so detailed error pages are on.",
                log =>
                {
                    log.Info(Host, "Server {ServerId} (shop-prod): ASPNETCORE_ENVIRONMENT={Environment}", 6018, "Development");
                    log.Warn(Host, null, "Server {ServerId} shows detailed error pages to visitors", 6018);
                }),
            new("start-default-used", Medium, Handled, true, "The setting Cache:Minutes is missing, so the app uses its default of 5 minutes.",
                log => log.Warn(Config, null, "Cache:Minutes is not set, using the default of {Minutes} minutes", 5)),
            new("start-certificate-soon", Easy, Expected, true, "The certificate expires in 12 days, and the app warns from 14 days on, as intended.",
                log => log.Warn(Host, null, "The certificate for {Host} expires in {Days} days (warning from {Limit} days)", "shop.example.com", 12, 14)),
        ];
    }
}

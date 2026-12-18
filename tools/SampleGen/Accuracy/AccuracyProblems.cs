namespace SampleGen.Accuracy;

/// <summary>All problems of the accuracy test, 20 from each part of the fake shop.</summary>
public static class AccuracyProblems
{
    public static IReadOnlyList<Problem> All { get; } =
    [
        .. Shop.Orders.OrderEndpoints.Map(),
        .. Shop.Payments.PaymentEndpoints.Map(),
        .. Shop.Identity.IdentityEndpoints.Map(),
        .. Shop.Inventory.InventoryEndpoints.Map(),
        .. Shop.Messaging.MessagingEndpoints.Map(),
        .. Shop.Imports.ImportEndpoints.Map(),
        .. Shop.Scheduling.SchedulingEndpoints.Map(),
        .. Shop.Startup.StartupTasks.Map(),
        .. Shop.Integrations.IntegrationEndpoints.Map(),
        .. Shop.Reports.ReportEndpoints.Map(),
    ];
}

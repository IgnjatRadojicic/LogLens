using Hangfire.Server;
using SampleApp.Configuration;
using SampleApp.Jobs;
using SampleApp.Orders;
using SampleApp.Payments;
using SampleApp.Reports;
using SampleApp.Users;

namespace SampleGen;

/// <summary>
/// One run of the fake app. Every sample file contains exactly this sequence, so all formats share one set of
/// expected results.
/// </summary>
public static class Scenario
{
    /// <summary>
    /// Distinct problems a good grouping should find: settings file missing, guest order total, payment capture,
    /// duplicate email, monthly report, digest email job (all its retries are one problem).
    /// </summary>
    public const int DistinctProblems = 6;

    public static void Run(ISampleLog log)
    {
        log.Info(Categories.Lifetime, "Application started. Press Ctrl+C to shut down.");
        log.Info(Categories.Lifetime, "Hosting environment: {EnvironmentName}", "Production");

        new SettingsLoader(log).LoadOrDefault("/app/config/appsettings.Production.json");

        var orders = new OrdersController(new OrderService(), log);
        var member = new Customer("Ana", 0.10m);
        (int Id, Customer? Customer)[] orderRuns = [(1042, null), (1043, member), (1050, null), (1051, member), (1077, null), (1093, null)];
        foreach (var (id, customer) in orderRuns)
        {
            orders.GetTotal(new Order(id, 120.50m, customer));
        }

        var checkout = new CheckoutController(new CheckoutService(new PaymentClient()), log);
        checkout.Submit(1043);
        checkout.Submit(1051);

        var auth = new AuthController(new UserRepository(), log);
        auth.Register("ana@example.com");
        auth.Register("marko@example.com");

        new ReportsController(new ReportBuilder(), log).BuildMonthly();

        RunJobWithRetries(log, jobId: 42, userId: 7, failedRuns: 4, maxRetries: 3);
        RunJobWithRetries(log, jobId: 57, userId: 9, failedRuns: 2, maxRetries: 3);

        log.Info(Categories.Lifetime, "Application is shutting down...");
    }

    /// <summary>Logs what Hangfire's AutomaticRetryAttribute logs: a warning per retry, an error when retries run out.</summary>
    private static void RunJobWithRetries(ISampleLog log, int jobId, int userId, int failedRuns, int maxRetries)
    {
        var job = new DigestEmailJob();
        for (var attempt = 1; attempt <= failedRuns; attempt++)
        {
            var exception = Worker.TryPerform(() => job.SendAsync(userId));
            if (exception is null)
            {
                return;
            }

            if (attempt <= maxRetries)
            {
                log.Warn(Categories.HangfireRetry, exception,
                    "Failed to process the job '{JobId}': an exception occurred. Retry attempt {RetryAttempt} of {RetryAttempts} will be performed in {Delay}.",
                    jobId, attempt, maxRetries, TimeSpan.FromSeconds(15 * attempt * attempt + 16));
            }
            else
            {
                log.Error(Categories.HangfireRetry, exception,
                    "Failed to process the job '{JobId}': an exception occurred. Job was automatically deleted because the retry attempt count exceeded {RetryAttempts}.",
                    jobId, maxRetries);
            }
        }
    }
}

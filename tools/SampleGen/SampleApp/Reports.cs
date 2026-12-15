namespace SampleApp.Reports;

public sealed class ReportBuilder
{
    // Two parallel loads fail: Task.WaitAll throws a real AggregateException with two inner exceptions.
    public void BuildMonthly()
    {
        var sales = Task.Run(LoadSales);
        var refunds = Task.Run(LoadRefunds);
        Task.WaitAll(sales, refunds);
    }

    private static void LoadSales() =>
        throw new TimeoutException("The operation has timed out while reading sales from the warehouse API.");

    private static void LoadRefunds() =>
        throw new InvalidDataException("Refund row 17 has an unknown currency 'XYZ'.");
}

public sealed class ReportsController(ReportBuilder reports, ISampleLog log)
{
    public void BuildMonthly()
    {
        log.Info("SampleApp.Reports.ReportsController", "Building the monthly report");
        try
        {
            reports.BuildMonthly();
        }
        catch (Exception ex)
        {
            log.Error("SampleApp.Reports.ReportsController", ex, "Monthly report failed");
        }
    }
}

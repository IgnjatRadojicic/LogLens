namespace Shop.Hosting;

/// <summary>Runs an endpoint or job and logs what it throws, as middleware does.</summary>
public static class RequestPipeline
{
    public static void Handle(this ISampleLog log, string logger, string template, Action endpoint, params object?[] args)
    {
        try
        {
            endpoint();
        }
        catch (Exception e)
        {
            log.Error(logger, e, template, args);
        }
    }

    /// <summary>The same for code that carries on without the result: a warning.</summary>
    public static void Optional(this ISampleLog log, string logger, string template, Action step, params object?[] args)
    {
        try
        {
            step();
        }
        catch (Exception e)
        {
            log.Warn(logger, e, template, args);
        }
    }
}

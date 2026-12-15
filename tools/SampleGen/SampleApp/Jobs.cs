using System.Net.Mail;

namespace SampleApp.Jobs
{
    public sealed class DigestEmailJob
    {
        public async Task SendAsync(int userId)
        {
            await Task.Yield();
            throw new SmtpException(SmtpStatusCode.MailboxBusy, "Mailbox unavailable. The server response was: 4.2.1 Try again later");
        }
    }
}

namespace Hangfire.Server
{
    // Stand-ins named like Hangfire's own classes, so job stack traces end in Hangfire frames as real ones do.
    // SampleGen does not reference Hangfire itself.
    public static class CoreBackgroundJobPerformer
    {
        public static void Perform(Func<Task> job) => job().GetAwaiter().GetResult();
    }

    public static class Worker
    {
        public static Exception? TryPerform(Func<Task> job)
        {
            try
            {
                CoreBackgroundJobPerformer.Perform(job);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }
    }
}

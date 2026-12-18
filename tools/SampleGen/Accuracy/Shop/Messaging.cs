using System.Net.Mail;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Messaging;

internal sealed record OrderPlaced(int OrderId, string Email, DateTime PlacedAt);

/// <summary>A mail server that fails as told.</summary>
internal sealed class MailServer(Exception failure)
{
    public void Deliver(MailMessage mail) => throw (mail.To.Count > 0 ? failure : new InvalidOperationException("A recipient must be specified."));
}

internal sealed class Mailer(MailServer server)
{
    private static readonly Dictionary<string, string> Templates = new() { ["welcome"] = "Hello {0}", ["shipped"] = "Order {0} left on {1}" };

    public void Send(string to, string subject)
    {
        using var mail = new MailMessage("shop@example.com", to, subject, "...");
        server.Deliver(mail);
    }

    public void SendToAll(string? to)
    {
        using var mail = new MailMessage { From = new MailAddress("shop@example.com"), Subject = "News" };
        if (to is not null)
        {
            mail.To.Add(to);
        }

        server.Deliver(mail);
    }

    public string Render(string template, params object[] values) => string.Format(null, Templates[template], values);
}

internal sealed class MessageReader
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, Type> Types = new() { ["OrderPlaced"] = typeof(OrderPlaced) };

    public object Read(string type, string body) => JsonSerializer.Deserialize(body, Types[type], Web)!;

    public OrderPlaced ReadOrder(string body) => (OrderPlaced)Read("OrderPlaced", body);
}

internal sealed class Outbox
{
    private readonly Channel<string> _channel = Channel.CreateBounded<string>(2);
    private readonly Queue<string> _pending = new();

    public void Publish(string message)
    {
        if (!_channel.Writer.TryWrite(message))
        {
            throw new InvalidOperationException("The outbox is full: 2 messages are waiting and nothing reads them.");
        }
    }

    public void Close() => _channel.Writer.Complete();

    public void PublishAsync(string message) => _channel.Writer.WriteAsync(message).AsTask().GetAwaiter().GetResult();

    public string TakePending() => _pending.Dequeue();
}

internal sealed class Broker(Exception failure)
{
    public void Publish(string queue, byte[] body)
    {
        const int limit = 262_144;
        if (body.Length > limit)
        {
            throw new ArgumentException($"Message for '{queue}' has {body.Length} bytes; the limit is {limit}.", nameof(body));
        }

        throw failure;
    }
}

internal static class MessagingEndpoints
{
    private const string Mail = "Shop.Messaging.Mailer";
    private const string Consumer = "Shop.Messaging.OrderConsumer";
    private const string Bus = "Shop.Messaging.Broker";

    private static void Send(ISampleLog log, int id, Exception failure, string to = "ana@example.com") =>
        log.Handle(Mail, "Mail {MailId} to {Email} failed", () => new Mailer(new(failure)).Send(to, "Your order"), id, to);

    public static IEnumerable<Problem> Map()
    {
        var reader = new MessageReader();
        var ok = new MailServer(new InvalidOperationException());
        return
        [
            new("mail-refused", Easy, Crash, true, "The mail server at smtp.example.com:587 does not accept connections: it is down, blocked, or the port is wrong.",
                log => Send(log, 3001, new SmtpException("Failure sending mail.", new SocketException((int)SocketError.ConnectionRefused)))),
            new("mail-login-required", Medium, Crash, true, "The mail server wants a login before it accepts mail, and the client sent no valid credentials.",
                log => Send(log, 3002, new SmtpException(SmtpStatusCode.MustIssueStartTlsFirst, "The SMTP server requires a secure connection or the client was not authenticated. The server response was: 5.7.0 Authentication Required."))),
            new("mail-mailbox-unknown", Easy, Crash, true, "The recipient's mailbox does not exist at the receiving server.",
                log => Send(log, 3003, new SmtpFailedRecipientException(SmtpStatusCode.MailboxUnavailable, "<anna@example.com>", "Mailbox unavailable. The server response was: 5.1.1 User unknown"), "anna@example.com")),
            new("mail-bad-address", Medium, Crash, true, "The address 'ana@@example.com' has two @ signs, so MailMessage refuses it before anything is sent.",
                log => Send(log, 3004, new InvalidOperationException(), "ana@@example.com")),
            new("mail-no-recipient", Medium, Crash, true, "The newsletter was sent without any recipient: the list of subscribers was empty.",
                log =>
                {
                    log.Info(Mail, "Newsletter {MailId}: {Count} subscribers", 3005, 0);
                    log.Handle(Mail, "Newsletter {MailId} failed", () => new Mailer(ok).SendToAll(null), 3005);
                }),
            new("mail-quota", Medium, Crash, true, "The daily sending limit of the mail account (500 mails) is used up.",
                log => Send(log, 3006, new SmtpException(SmtpStatusCode.ExceededStorageAllocation, "The server response was: 4.7.28 Daily sending quota of 500 messages exceeded"))),
            new("mail-template-missing", Easy, Crash, true, "There is no mail template called 'refund'; only welcome and shipped exist.",
                log => log.Handle(Mail, "Rendering mail {MailId} failed", () => new Mailer(ok).Render("refund", 1), 3007)),
            new("mail-template-values", Medium, Crash, true, "The template 'shipped' has two placeholders, the order and the date, but Render got only one value.",
                log => log.Handle(Mail, "Rendering mail {MailId} with template {Template} failed", () => new Mailer(ok).Render("shipped", 1042), 3008, "shipped")),
            new("queue-unknown-type", Medium, Crash, true, "The consumer has no class registered for the message type OrderPlacedV2; a newer version of the sender started to use it.",
                log => log.Handle(Consumer, "Message {MessageId} failed", () => reader.Read("OrderPlacedV2", "{}"), 3009)),
            new("queue-bad-date", Medium, Crash, true, "The message's placedAt is written as 18.12.2026, not in the ISO format that the JSON reader expects.",
                log =>
                {
                    log.Info(Consumer, "Message {MessageId} received: {Body}", 3010, "{\"orderId\":1,\"email\":\"a@example.com\",\"placedAt\":\"18.12.2026\"}");
                    log.Handle(Consumer, "Message {MessageId} failed", () => reader.ReadOrder("""{"orderId":1,"email":"a@example.com","placedAt":"18.12.2026"}"""), 3010);
                }),
            new("queue-cut-off", Medium, Crash, true, "The message body ends in the middle of the JSON, so it was cut off before it arrived.",
                log => log.Handle(Consumer, "Message {MessageId} failed", () => reader.ReadOrder("""{"orderId":1,"email":"a@exam"""), 3011)),
            new("queue-null-field", Hard, Crash, false, "The message has no email, so Email is null after reading, and the consumer calls ToLowerInvariant on it.",
                log => log.Handle(Consumer, "Message {MessageId} failed", () => LowerEmail(reader.ReadOrder("""{"orderId":1}""")), 3012)),
            new("queue-full", Medium, Crash, true, "The outbox holds its maximum of 2 waiting messages because no consumer reads them.",
                log =>
                {
                    var outbox = new Outbox();
                    outbox.Publish("a");
                    outbox.Publish("b");
                    log.Handle(Bus, "Publishing message {MessageId} failed", () => outbox.Publish("c"), 3013);
                }),
            new("queue-closed", Hard, Crash, true, "The message was published after the app had started to shut down and closed the outbox.",
                log =>
                {
                    var outbox = new Outbox();
                    outbox.Close();
                    log.Info(Bus, "Shutting down: outbox closed, message {MessageId} still to be sent", 3014);
                    log.Handle(Bus, "Publishing message {MessageId} failed", () => outbox.PublishAsync("d"), 3014);
                }),
            new("queue-empty", Medium, Crash, true, "TakePending dequeues without checking whether the queue holds anything, and it was empty.",
                log => log.Handle(Bus, "Sending the next pending message failed", () => new Outbox().TakePending())),
            new("queue-too-large", Easy, Crash, true, "The message has 300,000 bytes, more than the broker's limit of 262,144.",
                log => log.Handle(Bus, "Publishing message {MessageId} failed", () => new Broker(new InvalidOperationException()).Publish("exports", new byte[300_000]), 3016)),
            new("queue-access-refused", Medium, Crash, true, "The user shop-api has no write permission on the queue orders.",
                log => log.Handle(Bus, "Publishing message {MessageId} failed",
                    () => new Broker(new UnauthorizedAccessException("ACCESS_REFUSED - write access to queue 'orders' refused for user 'shop-api'")).Publish("orders", []), 3017)),
            new("queue-dead-letter", Medium, Handled, true, "The message failed 5 times because customer 8812 does not exist, so it was moved to the dead-letter queue.",
                log =>
                {
                    log.Info(Consumer, "Message {MessageId}: attempt {Attempt} of {Max} failed, customer {CustomerId} does not exist", 3018, 5, 5, 8812);
                    log.Warn(Consumer, null, "Message {MessageId} moved to the dead-letter queue", 3018);
                }),
            new("queue-duplicate-ignored", Medium, Expected, true, "The broker delivered the same message a second time, and the consumer skips messages it has already handled, as designed.",
                log =>
                {
                    log.Info(Consumer, "Message {MessageId} handled", 3019);
                    log.Warn(Consumer, null, "Message {MessageId} skipped: already handled", 3019);
                }),
            new("queue-lag", Hard, Handled, true, "Messages arrive faster than the single consumer handles them: 40 per second in, 12 per second out.",
                log =>
                {
                    log.Info(Consumer, "Queue {QueueId}: {In} messages/s in, {Out} messages/s out, {Consumers} consumer", 3020, 40, 12, 1);
                    log.Warn(Consumer, null, "Queue {QueueId} is {Minutes} minutes behind", 3020, 14);
                }),
        ];
    }

    private static string LowerEmail(OrderPlaced message) => message.Email.ToLowerInvariant();
}

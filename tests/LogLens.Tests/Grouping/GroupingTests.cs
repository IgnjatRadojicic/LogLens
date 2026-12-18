using LogLens.Core;
using LogLens.Core.Configuration;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;

namespace LogLens.Tests.Grouping;

/// <summary>Grouping rules on small hand-written ILogger logs shaped like Plantitask's.</summary>
public class GroupingTests
{
    private static GroupingResult Group(params string[] lines) =>
        new LogAnalyzer().AnalyzeLines(lines, "ilogger-simple").Grouping;

    private static readonly string[] SequenceEmpty =
    [
        "      System.InvalidOperationException: Sequence contains no elements",
        @"         at Plantitask.Infrastructure.Services.TaskService.GetAsync(Guid id) in C:\src\TaskService.cs:line 42",
        @"         at Plantitask.Api.Controllers.TasksController.Get(Guid id) in C:\src\TasksController.cs:line 20",
    ];

    [Theory]
    [InlineData("Payment capture failed for order 1043", "Payment capture failed for order {n}")]
    [InlineData("User 3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70 tried to capture order 88", "User {guid} tried to capture order {n}")]
    [InlineData("Failed to send verification code to ana@example.com", "Failed to send verification code to {email}")]
    [InlineData("Retry attempt 1 of 3 will be performed in 00:00:31.", "Retry attempt {n} of {n} will be performed in {time}.")]
    [InlineData("Failed to process the job '42': an exception occurred.", "Failed to process the job '{*}': an exception occurred.")]
    [InlineData("Calling https://api-m.sandbox.paypal.com/v2/checkout/orders failed", "Calling {url} failed")]
    [InlineData("Token expired at 2026-12-15T16:42:16.102+01:00", "Token expired at {date}")]
    [InlineData("Response {\"name\":\"UNPROCESSABLE_ENTITY\",\"details\":[{\"issue\":\"INSTRUMENT_DECLINED\"}]} from PayPal", "Response {json} from PayPal")]
    [InlineData("Ids [\"a\",\"b\"] were skipped", "Ids {json} were skipped")]
    [InlineData("Http2 connection to IX_Users_Email2 reset", "Http2 connection to IX_Users_Email2 reset")]
    [InlineData("Order {OrderId} has [3] items", "Order {OrderId} has [{n}] items")]
    [InlineData("PayPal returned 404 for order 7", "PayPal returned 404 for order {n}")]
    [InlineData("Response status code does not indicate success: 503 (Service Unavailable).", "Response status code does not indicate success: 503 (Service Unavailable).")]
    [InlineData("Upstream answered HTTP/1.1 500", "Upstream answered HTTP/{n} 500")]
    [InlineData("Order 404 was returned 3 times", "Order {n} was returned {n} times")]
    [InlineData("Request timed out after 1500ms", "Request timed out after {n}ms")]
    [InlineData("Health check completed after 5012.3456ms", "Health check completed after {n}ms")]
    [InlineData("Query took 1.5s, the limit is 2s", "Query took {n}s, the limit is {n}s")]
    [InlineData("Upload of 20MB rejected", "Upload of {n}MB rejected")]
    [InlineData("Order 12abc not found", "Order 12abc not found")]
    [InlineData("Couldn't find 'appsettings.Production.json'", "Couldn't find '{*}'")]
    public void Messages_lose_their_values(string message, string expected) =>
        Assert.Equal(expected, MessageNormalizer.Normalize(message));

    [Theory]
    [InlineData("Rate limit hit on /api/auth/login by ip:::1", "Rate limit hit on {*} by {*}")]
    [InlineData("Rate limit hit on /api/auth/refresh by u:3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70", "Rate limit hit on {*} by {*}")]
    [InlineData("Loaded plugin Plantitask.Plugins.Csv from C:\\plugins", "Loaded plugin {*} from {*}")]
    [InlineData("Connecting to db-2.internal:5432 failed.", "Connecting to {*} failed.")]
    [InlineData("Failed to send verification code to ana@example.com", "Failed to send verification code to {email}")]
    [InlineData("Failed to determine the https port for redirect.", "Failed to determine the https port for redirect.")]
    [InlineData("PayPal returned 404 for order 7", "PayPal returned 404 for order {n}")]
    [InlineData("Http2 connection to IX_Users_Email2 reset", "Http2 connection to IX_Users_Email2 reset")]
    [InlineData("Couldn't find 'appsettings.Production.json'", "Couldn't find '{*}'")]
    [InlineData("Order 12abc not found", "Order {*} not found")]
    public void Message_keys_replace_words_that_look_like_values(string message, string expected) =>
        Assert.Equal(expected, MessageNormalizer.Shape(message));

    [Fact]
    public void Messages_that_differ_only_in_value_like_words_are_one_problem()
    {
        var result = Group(
            "warn: RateLimiting[0]",
            "      Rate limit hit on /api/auth/login by ip:::1",
            "warn: RateLimiting[0]",
            "      Rate limit hit on /api/auth/refresh by u:3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70",
            "warn: RateLimiting[0]",
            "      Rate limit hit on /api/auth/register by ip:::1",
            "warn: RateLimiting[0]",
            "      Rate limit hit on /api/auth/login by ip:::1");

        var group = Assert.Single(result.Groups);
        Assert.Equal(4, group.Count);
        Assert.Equal(3, group.Messages.Count);
    }

    [Fact]
    public void Messages_that_differ_in_a_plain_word_are_different_problems()
    {
        var result = Group(
            "fail: Plantitask.Infrastructure.Services.NotificationService[0]",
            "      Failed to send email to user 42",
            "fail: Plantitask.Infrastructure.Services.NotificationService[0]",
            "      Failed to send sms to user 42");

        Assert.Equal(2, result.Groups.Count);
    }

    [Theory]
    [InlineData("Payment capture failed for order 1043", new[] { "1043" })]
    [InlineData("Information Microsoft.AspNetCore.Hosting.Diagnostics: Request starting HTTP/1.1 POST /api/checkout/1043", new[] { "1043" })]
    [InlineData("User 3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70 (ana@example.com) could not load 'settings.json'",
        new[] { "3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70", "ana@example.com", "settings.json" })]
    [InlineData("Retry attempt 1 of 3 will be performed in 00:00:31.", new string[0])]
    [InlineData("Response status code does not indicate success: 422 (Unprocessable Entity).", new string[0])]
    [InlineData("Token expired at 2026-12-15T16:42:16.102+01:00 for job '42'", new string[0])]
    public void Values_are_what_ties_one_line_to_another(string text, string[] expected) =>
        Assert.Equal(expected.Order(), MessageNormalizer.Values(text).Order());

    [Fact]
    public void Failed_calls_with_different_http_statuses_are_different_problems()
    {
        string[] Failure(string status) =>
        [
            "fail: Plantitask.Infrastructure.Services.PayPalService[0]",
            "      Capturing the order failed",
            $"      System.Net.Http.HttpRequestException: Response status code does not indicate success: {status}.",
            "         at System.Net.Http.HttpResponseMessage.EnsureSuccessStatusCode()",
            @"         at Plantitask.Infrastructure.Services.PayPalService.CaptureAsync(String orderId) in C:\src\PayPalService.cs:line 350",
        ];

        var result = Group([.. Failure("404 (Not Found)"), .. Failure("500 (Internal Server Error)"), .. Failure("404 (Not Found)")]);

        Assert.Equal(2, result.Groups.Count);
        Assert.Equal("HTTP status 404 (Not Found) from a call to another service.", Assert.Single(result.Groups[0].Facts));
        Assert.Equal(2, result.Groups[0].Count);
    }

    [Fact]
    public void The_fallback_reads_failures_logged_without_an_exception_from_their_level_word()
    {
        string[] lines =
        [
            "2026-12-15 10:00:01 | Information | Retrying after error in the sync job",
            "2026-12-15 10:00:02 | Error | PayPal create order failed: {\"name\":\"INVALID_REQUEST\"}",
            "2026-12-15 10:00:03 | Warning | Settings could not be loaded",
            "System.IO.FileNotFoundException: Could not find file 'a.json'.",
            "   at Plantitask.Settings.Reader.Read()",
            "2026-12-15 10:00:04 | Debug | " + new string('x', 50) + " Error later in the line",
            "2026-12-15 10:00:05 | Warning | Webhook signature verification failed",
        ];

        var events = new Core.Logs.LogReader().ReadLines(lines, "fallback").Events.ToList();

        Assert.Collection(
            events,
            e => Assert.Equal((2, Core.Logs.LogSeverity.Error, (string?)null), (e.LineNumber, e.Level, e.Exception?.Type)),
            e => Assert.Equal((4, Core.Logs.LogSeverity.Warning, "System.IO.FileNotFoundException"), (e.LineNumber, e.Level, e.Exception?.Type)),
            e => Assert.Equal((7, Core.Logs.LogSeverity.Warning), (e.LineNumber, e.Level)));
        Assert.EndsWith("Settings could not be loaded", events[1].Message, StringComparison.Ordinal); // the line before stays the message
        Assert.Equal(["2026-12-15 10:00:01 | Information | Retrying after error in the sync job"], events[0].ContextBefore);
    }

    [Fact]
    public void Information_without_an_exception_is_not_a_problem()
    {
        var result = Group("info: Plantitask.Api.Program[0]", "      Started");

        Assert.Empty(result.Groups);
        Assert.Equal(1, result.EventCount);
    }

    [Fact]
    public void Logged_failures_without_an_exception_group_by_their_message_without_values()
    {
        // The Result pattern: the failure is logged, then returned as Error.BadRequest(...), never thrown.
        var result = Group(
            "fail: Plantitask.Infrastructure.Services.PayPalService[0]",
            "      PayPal create order failed: {\"name\":\"UNPROCESSABLE_ENTITY\",\"debug_id\":\"a1b2c3\"}",
            "fail: Plantitask.Infrastructure.Services.PayPalService[0]",
            "      PayPal create order failed: {\"name\":\"INVALID_REQUEST\",\"debug_id\":\"d4e5f6\"}",
            "warn: Plantitask.Infrastructure.Services.PayPalService[0]",
            "      PayPal webhook signature verification failed");

        Assert.Equal(2, result.Groups.Count);
        var createOrder = result.Groups[0];
        Assert.Equal(FingerprintKind.Message, createOrder.Fingerprint.Kind);
        Assert.Equal(2, createOrder.Count);
        Assert.Single(createOrder.Messages);
        Assert.Equal(Core.Logs.LogSeverity.Warning, result.Groups[1].HighestLevel);
    }

    [Fact]
    public void An_event_id_groups_messages_even_when_their_wording_differs()
    {
        var result = Group(
            "fail: Plantitask.Infrastructure.Services.TaskService[1201]",
            "      Task 5 could not be moved",
            "fail: Plantitask.Infrastructure.Services.TaskService[1201]",
            "      Moving task 6 failed: the board is archived");

        var group = Assert.Single(result.Groups);
        Assert.Equal(FingerprintKind.EventId, group.Fingerprint.Kind);
        Assert.Equal(2, group.Messages.Count);
    }

    [Fact]
    public void The_same_exception_logged_by_the_middleware_and_the_app_counts_once()
    {
        var result = Group(
        [
            "fail: Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware[1]",
            "      An unhandled exception has occurred while executing the request.",
            .. SequenceEmpty,
            "fail: Plantitask.Api.Handlers.GlobalExceptionHandler[0]",
            "      Unhandled exception for GET /api/tasks/5",
            .. SequenceEmpty,
        ]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(1, group.Count);
        Assert.Equal(1, group.DuplicatesSkipped);
        Assert.Equal(["Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", "Plantitask.Api.Handlers.GlobalExceptionHandler"], group.Categories);
    }

    [Fact]
    public void A_duplicate_whose_fingerprint_differs_joins_the_group_it_repeats()
    {
        // The middleware's copy lacks the "Exception data:" block, so its fingerprint has no constraint name.
        string[] Saving(string category, bool withData) =>
        [
            $"fail: {category}[0]",
            "      Saving failed",
            "      Microsoft.EntityFrameworkCore.DbUpdateException: An error occurred while saving the entity changes. See the inner exception for details.",
            "       ---> Npgsql.PostgresException (0x80004005): 23505: duplicate key value violates unique constraint \"IX_Users_Email\"",
            .. withData ? (string[])["        Exception data:", "          SqlState: 23505", "          ConstraintName: IX_Users_Email"] : [],
            "         --- End of inner exception stack trace ---",
            @"         at Plantitask.Infrastructure.Services.UserProfileService.SaveAsync() in C:\src\UserProfileService.cs:line 80",
        ];

        var result = Group([.. Saving("Plantitask.Api.Handlers.GlobalExceptionHandler", withData: true), .. Saving("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", withData: false)]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(1, group.Count);
        Assert.Equal(1, group.DuplicatesSkipped);
        Assert.Contains("IX_Users_Email", group.Fingerprint.Key, StringComparison.Ordinal);
    }

    private static readonly string[] CompletedTransactionTop =
    [
        "      System.InvalidOperationException: Transaction is already completed",
        "         at Npgsql.NpgsqlCommand.set_DbTransaction(DbTransaction value)",
        "         at Microsoft.EntityFrameworkCore.Storage.RelationalCommand.ExecuteReaderAsync(RelationalCommandParameterObject parameterObject, CancellationToken cancellationToken)",
        "         at Microsoft.EntityFrameworkCore.Query.Internal.SingleQueryingEnumerable`1.AsyncEnumerator.MoveNextAsync()",
    ];

    // EF logs a failed query before rethrowing it, so its copy stops at EF's frames; it writes the exception twice.
    private static readonly string[] EfQueryFailed =
    [
        "fail: Microsoft.EntityFrameworkCore.Query[10100]",
        "      An exception occurred while iterating over the results of a query for context type 'Plantitask.Infrastructure.Data.ApplicationDbContext'.",
        .. CompletedTransactionTop,
        .. CompletedTransactionTop,
    ];

    private static readonly string[] BroadcastFailed =
    [
        "fail: Plantitask.Api.Services.TreeProgressBroadcaster[0]",
        "      Error broadcasting tree update to group 2069d36e-dd45-4e1e-8272-005f95be901b",
        .. CompletedTransactionTop,
        "         at Microsoft.EntityFrameworkCore.Query.ShapedQueryCompilingExpressionVisitor.SingleOrDefaultAsync[TSource](IAsyncEnumerable`1 asyncEnumerable, CancellationToken cancellationToken)",
        @"         at Plantitask.Infrastructure.Services.DashboardService.GetGroupTreeProgressAsync(Guid groupId) in C:\src\DashboardService.cs:line 359",
        @"         at Plantitask.Api.Services.TreeProgressBroadcaster.BroadcastTreeUpdateAsync(Guid groupId) in C:\src\TreeProgressBroadcaster.cs:line 38",
    ];

    [Fact]
    public void A_library_copy_logged_before_the_rethrow_joins_the_apps_fuller_copy()
    {
        var result = Group([.. EfQueryFailed, .. BroadcastFailed]);

        var group = Assert.Single(result.Groups);
        Assert.Equal((1, 1), (group.Count, group.DuplicatesSkipped));
        Assert.Equal("Plantitask.Api.Services.TreeProgressBroadcaster", group.Example.Category);
        Assert.Contains("DashboardService.GetGroupTreeProgressAsync", group.Fingerprint.Key, StringComparison.Ordinal);
        Assert.Equal(["Plantitask.Api.Services.TreeProgressBroadcaster", "Microsoft.EntityFrameworkCore.Query"], group.Categories);
    }

    [Fact]
    public void A_shorter_copy_logged_after_the_full_one_is_a_duplicate_of_it()
    {
        var result = Group([.. BroadcastFailed, .. EfQueryFailed]);

        var group = Assert.Single(result.Groups);
        Assert.Equal((1, 1), (group.Count, group.DuplicatesSkipped));
        Assert.Equal("Plantitask.Api.Services.TreeProgressBroadcaster", group.Example.Category);
    }

    [Fact]
    public void Copies_whose_frames_part_ways_are_different_failures()
    {
        string[] other =
        [
            "fail: Plantitask.Api.Services.KanbanBroadcaster[0]",
            "      Error broadcasting the board",
            "      System.InvalidOperationException: Transaction is already completed",
            "         at Npgsql.NpgsqlCommand.set_DbTransaction(DbTransaction value)",
            @"         at Plantitask.Infrastructure.Services.KanbanService.GetBoardAsync(Guid groupId) in C:\src\KanbanService.cs:line 77",
        ];

        var result = Group([.. EfQueryFailed, .. other]);

        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(0, result.DuplicatesSkipped);
    }

    private static string[] RedisDown(string caller, string host = "localhost:6379") =>
    [
        "fail: Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware[1]",
        "      An unhandled exception has occurred while executing the request.",
        $"      StackExchange.Redis.RedisConnectionException: The message timed out in the backlog attempting to send because no connection became available (5000ms) - Last Connection Exception: It was not possible to connect to the redis server(s) {host}/Interactive. ConnectTimeout, command=GET, timeout: 5000, inst: 0, qu: 0",
        $"       ---> StackExchange.Redis.RedisConnectionException: It was not possible to connect to the redis server(s) {host}/Interactive. ConnectTimeout",
        "         --- End of inner exception stack trace ---",
        @$"         at Plantitask.Infrastructure.Services.RedisService.{caller}(String key) in C:\src\RedisService.cs:line 33",
        @"         at Plantitask.Api.Controllers.AuthController.Handle() in C:\src\AuthController.cs:line 45",
    ];

    [Fact]
    public void A_server_that_cannot_be_reached_is_one_problem_whichever_method_called_it()
    {
        var result = Group([.. RedisDown("GetRefreshTokenAsync"), .. RedisDown("IsEmailVerifiedAsync"), .. RedisDown("GetRefreshTokenAsync")]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(3, group.Count);
        Assert.Equal(
            ["Plantitask.Infrastructure.Services.RedisService.GetRefreshTokenAsync", "Plantitask.Infrastructure.Services.RedisService.IsEmailVerifiedAsync"],
            group.Places);
        Assert.DoesNotContain("RedisService", group.Fingerprint.Key, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_servers_that_cannot_be_reached_are_two_problems()
    {
        var result = Group([.. RedisDown("GetRefreshTokenAsync"), .. RedisDown("GetRefreshTokenAsync", host: "cache.internal:6379")]);

        Assert.Equal(2, result.Groups.Count);
    }

    [Fact]
    public void Two_ports_on_one_host_are_two_problems()
    {
        var result = Group([.. RedisDown("GetRefreshTokenAsync"), .. RedisDown("GetRefreshTokenAsync", host: "localhost:6380")]);

        Assert.Equal(2, result.Groups.Count);
        Assert.Contains("localhost:6379", result.Groups[0].Fingerprint.Key, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Connection refused localhost:6379", "Connection refused localhost:6379")]
    [InlineData("Connection refused 127.0.0.1:5432", "Connection refused {n}:5432")]
    [InlineData("Connection refused [::1]:5432", "Connection refused [::{n}]:5432")]
    [InlineData("Retry 3 of 5: give up", "Retry {n} of {n}: give up")]
    public void Ports_stay_when_asked(string message, string expected) =>
        Assert.Equal(expected, MessageNormalizer.Normalize(message, keepPorts: true));

    [Fact]
    public void Ports_become_numbers_by_default() =>
        Assert.Equal("Connection refused localhost:{n}", MessageNormalizer.Normalize("Connection refused localhost:6379"));

    [Fact]
    public void Other_exceptions_still_split_by_the_method_that_threw_them()
    {
        string[] Empty(string method) =>
        [
            "fail: Plantitask.Api.Handlers.GlobalExceptionHandler[0]",
            "      Unhandled exception",
            "      System.InvalidOperationException: Sequence contains no elements",
            @$"         at Plantitask.Infrastructure.Services.TaskService.{method}(Guid id) in C:\src\TaskService.cs:line 42",
        ];

        var result = Group([.. Empty("GetAsync"), .. Empty("MoveAsync")]);

        Assert.Equal(2, result.Groups.Count);
        Assert.All(result.Groups, g => Assert.Single(g.Places));
    }

    [Fact]
    public void The_same_exception_from_the_same_logger_is_a_second_occurrence()
    {
        var result = Group(
        [
            "fail: Plantitask.Api.Handlers.GlobalExceptionHandler[0]",
            "      Unhandled exception for GET /api/tasks/5",
            .. SequenceEmpty,
            "fail: Plantitask.Api.Handlers.GlobalExceptionHandler[0]",
            "      Unhandled exception for GET /api/tasks/6",
            .. SequenceEmpty,
        ]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Count);
        Assert.Equal(0, group.DuplicatesSkipped);
    }

    [Fact]
    public void An_exception_is_a_problem_at_any_level()
    {
        var result = Group(["info: Plantitask.Infrastructure.Services.AuthService[0]", "      Google sign-in was cancelled", .. SequenceEmpty]);

        Assert.Equal(Core.Logs.LogSeverity.Information, Assert.Single(result.Groups).HighestLevel);
    }

    [Fact]
    public void Different_constraint_violations_are_different_problems()
    {
        string[] Violation(string constraint) =>
        [
            "fail: Plantitask.Api.Handlers.GlobalExceptionHandler[0]",
            "      Saving failed",
            "      Microsoft.EntityFrameworkCore.DbUpdateException: An error occurred while saving the entity changes. See the inner exception for details.",
            $"       ---> Npgsql.PostgresException (0x80004005): 23505: duplicate key value violates unique constraint \"{constraint}\"",
            "        Exception data:",
            "          SqlState: 23505",
            $"          ConstraintName: {constraint}",
            "         --- End of inner exception stack trace ---",
            @"         at Plantitask.Infrastructure.Services.UserProfileService.SaveAsync() in C:\src\UserProfileService.cs:line 80",
        ];

        var result = Group([.. Violation("IX_Users_Email"), .. Violation("IX_Users_UserName")]);

        Assert.Equal(2, result.Groups.Count);
        Assert.All(result.Groups, group => Assert.Contains("23505 (unique_violation", Assert.Single(group.Facts), StringComparison.Ordinal));
    }

    [Fact]
    public void Configured_app_prefixes_decide_what_is_the_apps_code()
    {
        var classifier = new InAppClassifier(InAppClassifier.DefaultLibraryPrefixes, ["Plantitask."]);

        Assert.True(classifier.IsInApp("Plantitask.Infrastructure.Services.PayPalService.CaptureAsync"));
        Assert.False(classifier.IsInApp("PayPalCheckoutSdk.Core.PayPalHttpClient.Execute")); // not on the library list, still not ours
        Assert.True(InAppClassifier.Default.IsInApp("PayPalCheckoutSdk.Core.PayPalHttpClient.Execute"));
    }

    [Fact]
    public void App_prefixes_are_guessed_from_categories_that_are_not_libraries()
    {
        string?[] categories =
        [
            "Microsoft.Hosting.Lifetime", "Plantitask.Infrastructure.Services.TaskService", "Hangfire.Server.Worker",
            "Plantitask.Api.Handlers.GlobalExceptionHandler", null, "Program",
        ];

        Assert.Equal(["Plantitask."], InAppClassifier.GuessAppPrefixes(categories, InAppClassifier.DefaultLibraryPrefixes));
    }

    [Fact]
    public void Libraries_that_log_under_their_own_names_are_not_guessed_as_the_app()
    {
        string?[] categories =
        [
            "MassTransit.ReceiveTransport", "Quartz.Core.QuartzSchedulerThread", "Duende.IdentityServer.Events.DefaultEventService",
            "Azure.Core", "Grpc.Net.Client.Internal.GrpcCall", "Polly.Retry", "Plantitask.Api.Controllers.TasksController",
        ];

        Assert.Equal(["Plantitask."], InAppClassifier.GuessAppPrefixes(categories, InAppClassifier.DefaultLibraryPrefixes));
    }

    [Fact]
    public void Frames_nearest_the_cause_come_first_and_library_frames_stand_in_when_there_are_no_app_frames()
    {
        var parser = new ExceptionParser();
        var wrapped = parser.Parse(
            """
            System.InvalidOperationException: Loading failed
             ---> System.IO.FileNotFoundException: Could not find file 'a.json'.
               at Plantitask.Settings.Reader.Read()
               --- End of inner exception stack trace ---
               at Plantitask.Settings.Loader.Load()
            """)!;
        var libraryOnly = parser.Parse(
            """
            System.Threading.Tasks.TaskCanceledException: The operation was canceled.
               at System.Net.Http.HttpClient.HandleFailure(Exception e)
            """)!;

        Assert.Equal(["Plantitask.Settings.Reader.Read", "Plantitask.Settings.Loader.Load"], Fingerprint.FramesNearestTheCause(wrapped));
        Assert.Equal(["System.Net.Http.HttpClient.HandleFailure"], Fingerprint.FramesNearestTheCause(libraryOnly));
    }

    [Fact]
    public void An_aggregate_exception_gets_the_same_frames_whether_or_not_the_log_kept_its_own_stack()
    {
        // Serilog and Microsoft.Extensions.Logging write AggregateException.ToString(), with the frames where WaitAll
        // was called; NLog writes the flattened copy, which has none.
        var parser = new ExceptionParser();
        var withOwnStack = parser.Parse(
            """
            System.AggregateException: One or more errors occurred. (Timed out.)
             ---> System.TimeoutException: Timed out.
               at SampleApp.Reports.ReportBuilder.LoadSales() in /src/Reports.cs:line 14
               --- End of inner exception stack trace ---
               at System.Threading.Tasks.Task.WaitAll(ReadOnlySpan`1 tasks)
               at SampleApp.Reports.ReportBuilder.BuildMonthly() in /src/Reports.cs:line 10
               at SampleApp.Reports.ReportsController.BuildMonthly() in /src/Reports.cs:line 27
            """)!;
        var flattened = parser.Parse(
            """
            System.AggregateException: One or more errors occurred. (Timed out.)
             ---> System.TimeoutException: Timed out.
               at SampleApp.Reports.ReportBuilder.LoadSales() in /src/Reports.cs:line 14
               --- End of inner exception stack trace ---
            """)!;

        Assert.Equal(["SampleApp.Reports.ReportBuilder.LoadSales"], Fingerprint.FramesNearestTheCause(withOwnStack));
        Assert.Equal(Fingerprint.FramesNearestTheCause(withOwnStack), Fingerprint.FramesNearestTheCause(flattened));
    }

    [Fact]
    public void Loglens_json_adds_to_the_defaults_and_its_app_prefixes_replace_the_guess()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loglens-{Guid.NewGuid():N}.json");
        File.WriteAllText(path,
            """
            {
              // comments and trailing commas are allowed
              "appPrefixes": ["Plantitask."],
              "libraryPrefixes": ["PayPalCheckoutSdk."],
              "sqlStates": { "P0001": "raise_exception" },
              "hints": { "System.NullReferenceException": "Check the profile lookup." },
              "connectionFailures": ["RabbitMQ.Client.Exceptions.ConnectFailureException"],
            }
            """);
        try
        {
            var options = LogLensOptions.Load(path);

            Assert.Equal(["Plantitask."], options.AppPrefixes);
            Assert.Contains("PayPalCheckoutSdk.", options.LibraryPrefixes);
            Assert.Contains("System.", options.LibraryPrefixes);
            Assert.Equal("raise_exception", options.SqlStates["P0001"]);
            Assert.True(options.SqlStates.ContainsKey("23505"));
            Assert.Equal("Check the profile lookup.", options.Hints["System.NullReferenceException"]);
            Assert.Equal([.. LogLensOptions.DefaultConnectionFailures, "RabbitMQ.Client.Exceptions.ConnectFailureException"], options.ConnectionFailures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_broken_loglens_json_names_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loglens-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{ "appPrefixes": ["Plantitask." """);
        try
        {
            var error = Assert.Throws<InvalidDataException>(() => LogLensOptions.Load(path));
            Assert.StartsWith($"{path} is not valid JSON:", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Without_loglens_json_the_defaults_apply() =>
        Assert.Same(LogLensOptions.Default, LogLensOptions.Load(Path.Combine(Path.GetTempPath(), "no-such-loglens.json")));
}

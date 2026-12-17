using LogLens.Core.Exceptions;

namespace LogLens.Tests.Exceptions;

public class ExceptionParserTests
{
    private readonly ExceptionParser _parser = new();

    private ExceptionInfo Parse(string text) =>
        _parser.Parse(text) ?? throw new Xunit.Sdk.XunitException("Expected an exception to be parsed.");

    [Fact]
    public void Header_and_frames_with_files_are_parsed()
    {
        var ex = Parse("""
            System.NullReferenceException: Object reference not set to an instance of an object.
               at SampleApp.Orders.OrderService.CalculateTotal(Order order) in /src/SampleGen/SampleApp/Orders.cs:line 10
               at SampleApp.Orders.OrdersController.GetTotal(Order order) in /src/SampleGen/SampleApp/Orders.cs:line 27
            """);

        Assert.Equal("System.NullReferenceException", ex.Type);
        Assert.Equal("Object reference not set to an instance of an object.", ex.Message);
        Assert.Equal(2, ex.Frames.Count);
        Assert.Equal(
            new FrameInfo("SampleApp.Orders.OrderService.CalculateTotal", "Order order", "/src/SampleGen/SampleApp/Orders.cs", 10, true),
            ex.Frames[0]);
        Assert.Null(ex.Inner);
        Assert.Empty(ex.AggregateInners);
        Assert.Empty(ex.Data);
    }

    [Fact]
    public void An_exception_written_twice_keeps_only_the_first_copys_frames()
    {
        // EF Core puts the exception in its message and passes it to the logger as well.
        var ex = Parse("""
            System.InvalidOperationException: Transaction is already completed
               at Npgsql.NpgsqlCommand.set_DbTransaction(DbTransaction value)
               at Microsoft.EntityFrameworkCore.Storage.RelationalCommand.ExecuteReaderAsync(RelationalCommandParameterObject parameterObject, CancellationToken cancellationToken)
            System.InvalidOperationException: Transaction is already completed
               at Npgsql.NpgsqlCommand.set_DbTransaction(DbTransaction value)
               at Microsoft.EntityFrameworkCore.Storage.RelationalCommand.ExecuteReaderAsync(RelationalCommandParameterObject parameterObject, CancellationToken cancellationToken)
            """);

        Assert.Equal(2, ex.Frames.Count);
        Assert.Equal("Transaction is already completed", ex.Message);
    }

    [Fact]
    public void Header_with_an_error_code_keeps_the_type_and_the_full_message()
    {
        var ex = Parse("Npgsql.PostgresException (0x80004005): 23505: duplicate key value violates unique constraint \"IX_Users_Email\"");

        Assert.Equal("Npgsql.PostgresException", ex.Type);
        Assert.Equal("23505: duplicate key value violates unique constraint \"IX_Users_Email\"", ex.Message);
    }

    [Fact]
    public void Message_continues_over_blank_lines_until_the_first_frame()
    {
        var ex = Parse("""
            Npgsql.PostgresException (0x80004005): 23505: duplicate key value violates unique constraint "IX_Users_Email"

            DETAIL: Key ("Email")=(ana@example.com) already exists.
               at SampleApp.Users.UserRepository.ExecuteInsert(String email) in /src/SampleGen/SampleApp/Users.cs:line 22
            """);

        Assert.Equal(
            "23505: duplicate key value violates unique constraint \"IX_Users_Email\"\n\nDETAIL: Key (\"Email\")=(ana@example.com) already exists.",
            ex.Message);
        Assert.Single(ex.Frames);
    }

    [Fact]
    public void Inner_exception_takes_its_frames_and_the_outer_frames_follow_the_end_marker()
    {
        var ex = Parse("""
            System.InvalidOperationException: Failed to load settings.
             ---> System.IO.FileNotFoundException: Could not find file 'a.json'.
               at App.Settings.ReadSettingsFile(String path)
               at App.Settings.Load(String path)
               --- End of inner exception stack trace ---
               at App.Settings.Load(String path)
               at App.Settings.LoadOrDefault(String path)
               at App.Program.Main()
            """);

        Assert.Equal("System.InvalidOperationException", ex.Type);
        Assert.Equal(3, ex.Frames.Count);
        Assert.Equal("App.Settings.Load", ex.Frames[0].Method);

        var inner = Assert.IsType<ExceptionInfo>(ex.Inner);
        Assert.Equal("System.IO.FileNotFoundException", inner.Type);
        Assert.Equal(2, inner.Frames.Count);
        Assert.Equal("App.Settings.ReadSettingsFile", inner.Frames[0].Method);
        Assert.Same(inner, ex.Innermost);
    }

    [Fact]
    public void Inner_exceptions_nest_to_any_depth()
    {
        var ex = Parse("""
            System.Exception: A
             ---> System.InvalidOperationException: B
             ---> System.TimeoutException: C
               at App.C()
               --- End of inner exception stack trace ---
               at App.B()
               --- End of inner exception stack trace ---
               at App.A()
            """);

        Assert.Equal("App.A", Assert.Single(ex.Frames).Method);
        Assert.Equal("App.B", Assert.Single(ex.Inner!.Frames).Method);
        Assert.Equal("System.TimeoutException", ex.Innermost.Type);
        Assert.Equal("App.C", Assert.Single(ex.Innermost.Frames).Method);
    }

    [Fact]
    public void Async_boundary_lines_are_skipped_and_frames_on_both_sides_are_kept()
    {
        var ex = Parse("""
            System.TimeoutException: Timed out.
               at App.Reports.LoadSales()
               at System.Threading.ExecutionContext.RunFromThreadPoolDispatchLoop(Thread threadPoolThread, ExecutionContext executionContext, ContextCallback callback, Object state)
            --- End of stack trace from previous location ---
               at System.Threading.Tasks.Task.ExecuteWithThreadLocal(Task& currentTaskSlot, Thread threadPoolThread)
            """);

        Assert.Equal(3, ex.Frames.Count);
        Assert.Equal("System.Threading.Tasks.Task.ExecuteWithThreadLocal", ex.Frames[2].Method);
        Assert.Equal("Task& currentTaskSlot, Thread threadPoolThread", ex.Frames[2].Parameters);
    }

    [Fact]
    public void Frame_without_pdb_information_has_no_file_or_line()
    {
        var ex = Parse("""
            System.Net.Http.HttpRequestException: Response status code does not indicate success: 422 (Unprocessable Entity).
               at System.Net.Http.HttpResponseMessage.EnsureSuccessStatusCode()
            """);

        var frame = Assert.Single(ex.Frames);
        Assert.Equal("System.Net.Http.HttpResponseMessage.EnsureSuccessStatusCode", frame.Method);
        Assert.Equal("", frame.Parameters);
        Assert.Null(frame.File);
        Assert.Null(frame.Line);
        Assert.False(frame.IsInApp);
    }

    [Fact]
    public void Windows_paths_in_frames_are_kept_whole()
    {
        var ex = Parse("""
            System.Exception: x
               at App.Worker.Run() in C:\src\App\Worker.cs:line 42
            """);

        Assert.Equal(@"C:\src\App\Worker.cs", ex.Frames[0].File);
        Assert.Equal(42, ex.Frames[0].Line);
    }

    [Fact]
    public void Exception_data_block_goes_into_Data()
    {
        var ex = Parse("""
            Npgsql.PostgresException (0x80004005): 23505: duplicate key
               at App.Users.Insert()
              Exception data:
                Severity: ERROR
                SqlState: 23505
                ConstraintName: IX_Users_Email
                Detail:
            """);

        Assert.Equal("23505", ex.Data["SqlState"]);
        Assert.Equal("IX_Users_Email", ex.Data["ConstraintName"]);
        Assert.Equal("", ex.Data["Detail"]);
        Assert.Equal("23505: duplicate key", ex.Message);
        Assert.Single(ex.Frames);
    }

    [Fact]
    public void File_name_line_goes_into_Data_not_the_message()
    {
        var ex = Parse("""
            System.IO.FileNotFoundException: Could not find file '/app/a.json'.
            File name: '/app/a.json'
               at App.Settings.Read()
            """);

        Assert.Equal("Could not find file '/app/a.json'.", ex.Message);
        Assert.Equal("/app/a.json", ex.Data["FileName"]);
    }

    [Fact]
    public void Aggregate_inner_blocks_after_the_first_are_collected()
    {
        var ex = Parse("""
            System.AggregateException: One or more errors occurred. (A) (B) (C)
             ---> System.TimeoutException: A
               at App.LoadA()
               --- End of inner exception stack trace ---
               at App.Build()
             ---> (Inner Exception #1) System.IO.InvalidDataException: B
               at App.LoadB()<---

             ---> (Inner Exception #2) System.InvalidOperationException: C
             ---> System.FormatException: C1
               at App.Parse()
               --- End of inner exception stack trace ---
               at App.LoadC()<---

            """);

        Assert.Equal("System.TimeoutException", ex.Inner!.Type);
        Assert.Equal("App.Build", Assert.Single(ex.Frames).Method);
        Assert.Equal(2, ex.AggregateInners.Count);

        Assert.Equal("System.IO.InvalidDataException", ex.AggregateInners[0].Type);
        Assert.Equal("App.LoadB", Assert.Single(ex.AggregateInners[0].Frames).Method);

        var third = ex.AggregateInners[1];
        Assert.Equal("System.InvalidOperationException", third.Type);
        Assert.Equal("App.LoadC", Assert.Single(third.Frames).Method);
        Assert.Equal("System.FormatException", third.Inner!.Type);
        Assert.Equal("App.Parse", Assert.Single(third.Inner.Frames).Method);
    }

    [Fact]
    public void Inner_exception_on_the_same_line_as_the_message_is_split_off()
    {
        // .NET Framework wrote " ---> " on the message line.
        var ex = Parse("""
            System.InvalidOperationException: Outer failed. ---> System.TimeoutException: Inner failed.
               at App.Inner()
               --- End of inner exception stack trace ---
               at App.Outer()
            """);

        Assert.Equal("Outer failed.", ex.Message);
        Assert.Equal("System.TimeoutException", ex.Inner!.Type);
        Assert.Equal("Inner failed.", ex.Inner.Message);
        Assert.Equal("App.Outer", Assert.Single(ex.Frames).Method);
    }

    [Fact]
    public void Indentation_does_not_matter()
    {
        const string plain = """
            System.InvalidOperationException: Outer
             ---> System.TimeoutException: Inner
               at App.Inner()
               --- End of inner exception stack trace ---
               at App.Outer()
            """;
        var indented = string.Join('\n', plain.Split('\n').Select(line => "      " + line));

        var a = Parse(plain);
        var b = Parse(indented);

        Assert.Equal(a.Type, b.Type);
        Assert.Equal(a.Frames, b.Frames);
        Assert.Equal(a.Inner!.Frames, b.Inner!.Frames);
    }

    [Fact]
    public void Windows_and_unix_line_endings_give_the_same_result()
    {
        const string text = "System.Exception: line one\n\nline two\n   at App.Run()\n";

        var unix = Parse(text);
        var windows = Parse(text.Replace("\n", "\r\n"));

        Assert.Equal(unix.Message, windows.Message);
        Assert.Equal(unix.Frames, windows.Frames);
    }

    [Fact]
    public void Exception_without_frames_or_message_parses()
    {
        var noFrames = Parse("System.OperationCanceledException: The operation was canceled.");
        Assert.Empty(noFrames.Frames);

        var noMessage = Parse("System.Exception");
        Assert.Equal("System.Exception", noMessage.Type);
        Assert.Equal("", noMessage.Message);
    }

    [Fact]
    public void Lines_after_the_frames_are_ignored()
    {
        var ex = Parse("""
            System.Exception: boom
               at App.Run()
            info: Microsoft.Hosting.Lifetime[0]
                  Application is shutting down...
            """);

        Assert.Equal("boom", ex.Message);
        Assert.Single(ex.Frames);
    }

    [Fact]
    public void Leading_blank_lines_are_skipped_and_non_exception_text_gives_null()
    {
        Assert.NotNull(_parser.Parse("\n\n  System.Exception: x"));
        Assert.Null(_parser.Parse("info: Microsoft.Hosting.Lifetime[0]\n      Application started."));
        Assert.Null(_parser.Parse(""));
    }

    [Theory]
    [InlineData("System.NullReferenceException: Object reference not set to an instance of an object.")]
    [InlineData("      Microsoft.EntityFrameworkCore.DbUpdateException: An error occurred while saving the entity changes.")]
    [InlineData("Npgsql.PostgresException (0x80004005): 23505: duplicate key")]
    [InlineData("App.Outer+NestedException: x")]
    [InlineData("System.Exception")]
    public void Exception_start_lines_are_recognised(string line) =>
        Assert.True(ExceptionParser.LooksLikeExceptionStart(line));

    [Theory]
    [InlineData("info: Microsoft.Hosting.Lifetime[0]")]
    [InlineData("Customer lookup returned no rows for order 1042")]
    [InlineData("DETAIL: Key (\"Email\")=(ana@example.com) already exists.")]
    [InlineData("   at App.Run()")]
    [InlineData("TimeoutException")]
    [InlineData("--- End of inner exception stack trace ---")]
    [InlineData("")]
    public void Other_lines_are_not_exception_starts(string line) =>
        Assert.False(ExceptionParser.LooksLikeExceptionStart(line));

    [Fact]
    public void Library_frames_are_classified_by_prefix_and_the_list_can_be_replaced()
    {
        const string text = """
            System.Exception: x
               at Hangfire.Server.Worker.Perform()
               at Acme.Billing.Invoice.Send()
               at lambda_method12(Closure, Object)
            """;

        var byDefault = Parse(text);
        Assert.Equal([false, true, false], byDefault.Frames.Select(f => f.IsInApp));
        Assert.Equal("Acme.Billing.Invoice.Send", Assert.Single(byDefault.InAppFrames).Method);

        var custom = new ExceptionParser(new InAppClassifier(["Acme."])).Parse(text)!;
        Assert.Equal([true, false, true], custom.Frames.Select(f => f.IsInApp));
    }
}

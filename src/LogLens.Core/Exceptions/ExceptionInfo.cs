namespace LogLens.Core.Exceptions;

/// <summary>One exception recovered from its text (what <see cref="Exception.ToString"/> writes).</summary>
/// <param name="Type">Full type name, e.g. <c>Microsoft.EntityFrameworkCore.DbUpdateException</c>.</param>
/// <param name="Message">The message; can span several lines (Postgres puts DETAIL after a blank line).</param>
/// <param name="Frames">This exception's own frames, top (throw site) first. Inner exceptions hold theirs.</param>
/// <param name="Inner">The <c>---&gt;</c> inner exception, if any.</param>
/// <param name="AggregateInners">
/// For an AggregateException, the inner exceptions after the first: the <c>(Inner Exception #1)</c>,
/// <c>#2</c>... blocks. The first one is <see cref="Inner"/>.
/// </param>
/// <param name="Data">
/// Key/value facts: the <c>Exception data:</c> block (Npgsql's SqlState, ConstraintName...) and
/// <c>FileName</c> from a FileNotFoundException's <c>File name: '...'</c> line.
/// </param>
public sealed record ExceptionInfo(
    string Type,
    string Message,
    IReadOnlyList<StackFrame> Frames,
    ExceptionInfo? Inner,
    IReadOnlyList<ExceptionInfo> AggregateInners,
    IReadOnlyDictionary<string, string> Data)
{
    /// <summary>The last exception in the <see cref="Inner"/> chain: usually the real cause.</summary>
    public ExceptionInfo Innermost => Inner?.Innermost ?? this;

    public IEnumerable<StackFrame> InAppFrames => Frames.Where(frame => frame.IsInApp);
}

/// <summary>One <c>at ...</c> line.</summary>
/// <param name="Method">Type and method, e.g. <c>SampleApp.Orders.OrderService.CalculateTotal</c>.</param>
/// <param name="Parameters">The parameter list as written, e.g. <c>Order order</c>.</param>
/// <param name="File">Source file, when the app shipped its .pdb files; production logs often have none.</param>
/// <param name="Line">Line number, when <see cref="File"/> is known.</param>
/// <param name="IsInApp">False for library code (System., Microsoft., Npgsql....), see <see cref="InAppClassifier"/>.</param>
public sealed record StackFrame(string Method, string Parameters, string? File, int? Line, bool IsInApp);

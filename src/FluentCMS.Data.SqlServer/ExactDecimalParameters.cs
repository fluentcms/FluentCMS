using System.Data.Common;
using FluentCMS.Core.Schema.FieldTypes;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FluentCMS.Data.SqlServer;

// EF declares a parameter compared with a decimal column with the column's precision and scale, and SqlClient rounds a
// value with more places to them, so a filter price eq 1.2345 on a decimal(18,2) column matched a stored 1.23 (#4112). A
// value that does not fit is sent with digits of its own instead, which the server compares exactly. A write never sends
// one: validation refuses a value its column cannot hold.
internal sealed class ExactDecimalParameters : DbCommandInterceptor
{
    public static readonly ExactDecimalParameters Instance = new();

    private const byte MaxPrecision = 38;

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
        Widened(command, result);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Widened(command, result));

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
        Widened(command, result);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Widened(command, result));

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) =>
        Widened(command, result);

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Widened(command, result));

    internal static void Widen(DbCommand command)
    {
        foreach (DbParameter parameter in command.Parameters)
        {
            // A decimal has at most 29 digits, so decimal(38, its scale) holds any value.
            if (parameter is { Value: decimal value, Precision: > 0 } && DecimalFieldType.Fits(value, parameter.Precision, parameter.Scale) is not null)
            {
                parameter.Precision = MaxPrecision;
                parameter.Scale = value.Scale;
            }
        }
    }

    private static T Widened<T>(DbCommand command, T result)
    {
        Widen(command);
        return result;
    }
}

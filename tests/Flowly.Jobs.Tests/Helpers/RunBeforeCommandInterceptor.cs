using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Flowly.Jobs.Tests.Helpers;

internal sealed class RunBeforeCommandInterceptor(string commandFragment, int occurrence = 1) : DbCommandInterceptor
{
    private int _matchingCommands;

    public Func<Task>? Action { get; set; }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        await RunBefore(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        await RunBefore(command);
        return result;
    }

    private async Task RunBefore(DbCommand command)
    {
        if (Action is not { } action || command.CommandText.Contains(commandFragment) == false || ++_matchingCommands < occurrence)
            return;

        Action = null;
        await action();
    }
}

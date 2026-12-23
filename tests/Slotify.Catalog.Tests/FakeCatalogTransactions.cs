using OperationResult;
using Slotify.Catalog.Application;

namespace Slotify.Catalog.Tests;

internal sealed class FakeCatalogTransactions(List<string> calls) : ICatalogTransactions
{
    public int Begun { get; private set; }

    public int Commits { get; private set; }

    public int Rollbacks { get; private set; }

    public int Attempts { get; set; } = 1;

    public bool CommitUnknown { get; set; }

    public bool CommitUnknownPersisted { get; set; }

    public Action? OnRollback { get; set; }

    public Action? OnCommitUnknown { get; set; }

    public List<object?> VerifiedWith { get; } = [];

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken)
    {
        var commitUnknownPending = CommitUnknown;
        for (var attempt = 1; ; attempt++)
        {
            Begun++;
            calls.Add("begin");

            var result = await work(cancellationToken);
            if (!result.TryGetValue(out var value))
            {
                Rollback();
                return result;
            }

            if (attempt < Attempts)
            {
                Rollback();
                continue;
            }

            if (commitUnknownPending)
            {
                commitUnknownPending = false;
                OnCommitUnknown?.Invoke();
                if (verifySucceeded is not null)
                {
                    VerifiedWith.Add(value);
                    if (await verifySucceeded(value, cancellationToken))
                    {
                        Commit();
                        return result;
                    }
                }

                if (CommitUnknownPersisted)
                {
                    calls.Add("commit-lost");
                }
                else
                {
                    Rollback();
                }

                continue;
            }

            Commit();
            return result;
        }
    }

    private void Commit()
    {
        Commits++;
        calls.Add("commit");
    }

    private void Rollback()
    {
        Rollbacks++;
        calls.Add("rollback");
        OnRollback?.Invoke();
    }
}

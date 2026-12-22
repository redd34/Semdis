using System.Reflection;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

// A store whose write is slow (a database, say). The caller's own token fires during the write.
public class SlowWrite : DispatchProxy
{
    private ISemdisStore _inner = null!;
    private CancellationTokenSource _caller = null!;

    public static ISemdisStore Over(ISemdisStore inner, CancellationTokenSource caller)
    {
        ISemdisStore proxy = Create<ISemdisStore, SlowWrite>();
        ((SlowWrite)(object)proxy)._inner = inner;
        ((SlowWrite)(object)proxy)._caller = caller;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name != nameof(ISemdisStore.TryStoreAsync))
        {
            return method.Invoke(_inner, args);
        }

        return new ValueTask<StoreResult>(Delayed(method, args!));
    }

    private async Task<StoreResult> Delayed(MethodInfo method, object?[] args)
    {
        await _caller.CancelAsync(); // the caller's timeout fires during the write
        await Task.Delay(50); // the write itself takes a moment, inside the 100 ms admission deadline
        return await (ValueTask<StoreResult>)method.Invoke(_inner, args)!;
    }
}

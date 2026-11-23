using System.Collections.Concurrent;

using Whalefleet.Application.Common;

namespace Whalefleet.Application.Abstractions.Agents;

/// <summary>协调管理操作与连接配置切换。</summary>
public sealed class HostOperations
{
    private readonly ConcurrentDictionary<Guid, State> _hosts = new();

    public IDisposable Begin(Guid hostId)
    {
        var state = _hosts.GetOrAdd(hostId, _ => new State());
        lock (state)
        {
            if (state.Drained is not null)
            {
                throw BusinessException.HostUnreachable("主机连接正在切换，请稍后重试");
            }

            state.Active++;
        }

        return new Lease(state, cutover: false);
    }

    public async Task<IDisposable> QuiesceAsync(Guid hostId, CancellationToken cancellationToken)
    {
        var state = _hosts.GetOrAdd(hostId, _ => new State());
        Task wait;
        lock (state)
        {
            if (state.Drained is not null)
            {
                throw BusinessException.HostUnreachable("主机连接正在切换");
            }

            state.Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (state.Active == 0)
            {
                state.Drained.TrySetResult();
            }

            wait = state.Drained.Task;
        }

        var lease = new Lease(state, cutover: true);
        try
        {
            await wait.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            return lease;
        }
        catch (TimeoutException)
        {
            lease.Dispose();
            throw BusinessException.HostUnreachable("主机仍有活动操作，已保留旧连接");
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private sealed class State
    {
        public int Active { get; set; }
        public TaskCompletionSource? Drained { get; set; }
    }

    private sealed class Lease(State state, bool cutover) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (state)
            {
                if (cutover)
                {
                    state.Drained = null;
                }
                else if (--state.Active == 0)
                {
                    state.Drained?.TrySetResult();
                }
            }
        }
    }
}

namespace Devo6.WorkFlow.Tests;

/// <summary>
/// Tests can advance scheduled one-shot timers without waiting for wall-clock time.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private DateTimeOffset utcNow = DateTimeOffset.UnixEpoch;

    /// <summary>Gets the current manually controlled UTC time.</summary>
    public override DateTimeOffset GetUtcNow()
    {
        lock (gate)
        {
            return utcNow;
        }
    }

    /// <summary>Creates a timer managed by this provider.</summary>
    /// <param name="callback">Callback to run when the timer becomes due.</param>
    /// <param name="state">State passed to the callback.</param>
    /// <param name="dueTime">Delay before the timer fires.</param>
    /// <param name="period">Repeat period; test timers are used as one-shot timers.</param>
    /// <returns>The created timer.</returns>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new ManualTimer(this, callback, state);
        lock (gate)
        {
            timers.Add(timer);
            timer.Change(dueTime, period);
        }

        return timer;
    }

    /// <summary>Moves the clock forward and fires timers that became due.</summary>
    /// <param name="amount">The amount of virtual time to advance.</param>
    public void Advance(TimeSpan amount)
    {
        if (amount < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        ManualTimer[] dueTimers;
        lock (gate)
        {
            utcNow += amount;
            dueTimers = timers.Where(timer => timer.IsDue(utcNow)).ToArray();
            foreach (ManualTimer timer in dueTimers)
            {
                timer.MarkFired();
            }
        }

        foreach (ManualTimer timer in dueTimers)
        {
            timer.Fire();
        }
    }

    /// <summary>Represents a timer scheduled by the manual provider.</summary>
    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset? dueAt;
        private bool disposed;

        /// <summary>Changes the timer due time.</summary>
        /// <param name="dueTime">Delay before the next callback.</param>
        /// <param name="period">Repeat period.</param>
        /// <returns>Whether the timer remains active.</returns>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner.gate)
            {
                if (disposed)
                {
                    return false;
                }

                dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner.utcNow + dueTime;
                return true;
            }
        }

        /// <summary>Disables the timer.</summary>
        public void Dispose()
        {
            lock (owner.gate)
            {
                disposed = true;
                dueAt = null;
            }
        }

        /// <summary>Disables the timer asynchronously.</summary>
        /// <returns>A completed disposal operation.</returns>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        /// <summary>Checks whether the timer is due at the supplied time.</summary>
        /// <param name="now">Current virtual time.</param>
        /// <returns>Whether the timer should fire.</returns>
        public bool IsDue(DateTimeOffset now)
        {
            lock (owner.gate)
            {
                return !disposed && dueAt is DateTimeOffset due && due <= now;
            }
        }

        /// <summary>Marks the timer as fired.</summary>
        public void MarkFired()
        {
            lock (owner.gate)
            {
                dueAt = null;
            }
        }

        /// <summary>Invokes the timer callback.</summary>
        public void Fire()
        {
            callback(state);
        }
    }
}

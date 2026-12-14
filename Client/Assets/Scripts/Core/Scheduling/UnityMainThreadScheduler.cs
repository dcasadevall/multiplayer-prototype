using System;
using System.Collections.Generic;
using System.Threading;
using Shared.Scheduling;
using UnityEngine;

namespace Core.Scheduling
{
    /// <summary>
    /// Unity implementation of <see cref="IScheduler"/> that runs tasks on the main thread.
    /// <para>
    /// Timing is driven by Unity's own <c>Update</c> loop rather than <see cref="Timer"/>:
    /// WebGL builds are single threaded and have no working thread-pool timers, so a
    /// Timer-based scheduler silently never fires in the browser. Driving everything from
    /// Update also means scheduled work is naturally main-thread safe on every platform.
    /// </para>
    /// </summary>
    public class UnityMainThreadScheduler : IScheduler
    {
        private readonly MainThreadDispatcher _dispatcher;

        /// <summary>
        /// A <see cref="MonoBehaviour"/> that owns the scheduled entries and ticks them each frame.
        /// </summary>
        private class MainThreadDispatcher : MonoBehaviour
        {
            private readonly List<ScheduledTask> _tasks = new();
            private readonly List<ScheduledTask> _due = new();

            public void Update()
            {
                var now = DateTime.UtcNow;

                // Collect first, then invoke: a task may add or cancel tasks while running.
                _due.Clear();
                lock (_tasks)
                {
                    for (var i = _tasks.Count - 1; i >= 0; i--)
                    {
                        var task = _tasks[i];
                        if (task.Cancelled)
                        {
                            _tasks.RemoveAt(i);
                            continue;
                        }

                        if (now >= task.NextRunUtc)
                        {
                            task.NextRunUtc = now + task.Period;
                            _due.Add(task);
                        }
                    }
                }

                foreach (var task in _due)
                {
                    if (task.Cancelled)
                    {
                        continue;
                    }

                    try
                    {
                        task.Action();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"Scheduled task threw: {ex}");
                    }
                }
            }

            public void Add(ScheduledTask task)
            {
                lock (_tasks)
                {
                    _tasks.Add(task);
                }
            }
        }

        private sealed class ScheduledTask : IDisposable
        {
            public Action Action { get; }
            public TimeSpan Period { get; }
            public DateTime NextRunUtc { get; set; }
            public bool Cancelled { get; private set; }

            public ScheduledTask(Action action, TimeSpan initialDelay, TimeSpan period)
            {
                Action = action;
                // A non-positive period would re-run every frame forever; treat it as "once per frame".
                Period = period > TimeSpan.Zero ? period : TimeSpan.FromMilliseconds(1);
                NextRunUtc = DateTime.UtcNow + (initialDelay > TimeSpan.Zero ? initialDelay : TimeSpan.Zero);
            }

            public void Dispose() => Cancelled = true;
        }

        public UnityMainThreadScheduler()
        {
            var go = new GameObject("MainThreadScheduler");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _dispatcher = go.AddComponent<MainThreadDispatcher>();
        }

        public IDisposable ScheduleAtFixedRate(Action action, TimeSpan initialDelay, TimeSpan period,
            CancellationToken cancellationToken = default)
        {
            var task = new ScheduledTask(action, initialDelay, period);
            _dispatcher.Add(task);

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(task.Dispose);
            }

            return task;
        }

        public IDisposable ScheduleAtFixedRate(Action task, TimeSpan initialDelay, TimeSpan period,
            SynchronizationContext context, CancellationToken cancellationToken = default)
        {
            // This scheduler always runs on the main thread, so the context is implicit.
            return ScheduleAtFixedRate(task, initialDelay, period, cancellationToken);
        }
    }
}

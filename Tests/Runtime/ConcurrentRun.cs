using System;
using System.Collections.Concurrent;
using System.Threading;
using NUnit.Framework;

namespace Strada.Core.Tests
{
    /// <summary>
    /// Runs a body on several dedicated threads that all start together. Task.Run workers
    /// start whenever the pool gets to them, so the first could finish before the last
    /// began and a "concurrent" test ran its bodies one after another (M09-67). Every
    /// wait is bounded, and a worker's exception fails the test instead of vanishing with
    /// its thread (M09-68).
    /// </summary>
    public static class ConcurrentRun
    {
        public static void Run(int threadCount, Action<int> body, int timeoutMs = 10000)
        {
            var start = new Barrier(threadCount);
            var errors = new ConcurrentQueue<Exception>();
            var threads = new Thread[threadCount];
            for (int t = 0; t < threadCount; t++)
            {
                int index = t;
                threads[t] = new Thread(() =>
                {
                    try
                    {
                        if (!start.SignalAndWait(timeoutMs))
                            throw new TimeoutException($"worker {index}: the other workers never reached the start barrier");
                        body(index);
                    }
                    catch (Exception e)
                    {
                        errors.Enqueue(e);
                    }
                }) { IsBackground = true };
                threads[t].Start();
            }

            for (int t = 0; t < threadCount; t++)
                Assert.That(threads[t].Join(timeoutMs), Is.True, $"worker {t} did not finish within {timeoutMs} ms");
            start.Dispose();

            if (!errors.IsEmpty)
                Assert.Fail($"{errors.Count} worker(s) threw; first: {errors.ToArray()[0]}");
        }
    }
}

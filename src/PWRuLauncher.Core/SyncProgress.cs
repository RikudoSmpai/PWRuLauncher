using System;

namespace PWRuLauncher.Core
{
    /// <summary>Прогресс без очереди: вызывается в том же потоке, где идёт работа.</summary>
    internal sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public SyncProgress(Action<T> report) { _report = report; }
        public void Report(T value) => _report(value);
    }
}

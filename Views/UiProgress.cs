using System;
using System.Threading;
using System.Windows.Threading;

namespace XCraft.Views
{
    /// <summary>在界面线程上创建。后台线程只替换最新进度，避免每个数据块都触发一次界面更新。</summary>
    internal sealed class UiProgress<T> : IDisposable where T : class
    {
        private readonly DispatcherTimer _timer;
        private T _pending;

        public UiProgress(Action<T> apply)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            _timer.Tick += (s, e) =>
            {
                var update = Interlocked.Exchange(ref _pending, null);
                if (update != null) apply(update);
            };
            _timer.Start();
        }

        public void Report(T update) => Interlocked.Exchange(ref _pending, update);

        public void Dispose()
        {
            _timer.Stop();
            Interlocked.Exchange(ref _pending, null);
        }
    }
}

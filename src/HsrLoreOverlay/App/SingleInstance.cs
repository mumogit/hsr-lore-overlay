namespace HsrLoreOverlay.App;

/// <summary>
/// 二重起動を防ぐ。すでに起動しているときは、2つ目の起動から1つ目に終了を頼めるようにする
/// （終了のしかたが分からなくても、もう一度起動すれば終了できる）。
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\HsrLoreOverlay";
    private const string ExitEventName = @"Local\HsrLoreOverlay.Exit";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _exitEvent;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle exitEvent)
    {
        _mutex = mutex;
        _exitEvent = exitEvent;
    }

    /// <summary>
    /// 最初の起動なら作って返す。すでに起動していれば null。
    /// wait を渡すと、前のものが終わるのをその時間まで待つ（アプリの更新のあと、新しい版が前の版の終わりを待つとき）。
    /// </summary>
    public static SingleInstance? TryAcquire(TimeSpan wait = default)
    {
        var mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            var acquired = false;
            if (wait > TimeSpan.Zero)
            {
                try
                {
                    acquired = mutex.WaitOne(wait);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true; // 前のものが手放さずに終わった（持ち主はこちらに移っている）
                }
            }
            if (!acquired)
            {
                mutex.Dispose();
                return null;
            }
        }
        return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName));
    }

    /// <summary>すでに起動しているアプリに終了を頼む。</summary>
    public static bool RequestExit()
    {
        if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent)) return false;
        using (exitEvent) return exitEvent.Set();
    }

    /// <summary>終了を頼まれたら、呼び出したスレッド（UIのスレッド）で action を実行する。</summary>
    public void OnExitRequested(Action action)
    {
        var context = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _exitEvent, (_, _) => context.Post(_ => action(), null), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _exitEvent.Dispose();
        _mutex.Dispose();
    }
}

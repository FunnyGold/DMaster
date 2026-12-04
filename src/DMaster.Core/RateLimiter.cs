using System.Diagnostics;

namespace DMaster.Core;

/// <summary>令牌桶限速器，所有分段共享。</summary>
public sealed class RateLimiter
{
    private readonly object _lock = new();
    private double _allowance;
    private long _lastTicks = Stopwatch.GetTimestamp();

    private long _bytesPerSecond;

    /// <summary>限制速率（字节/秒），0 表示不限速。可运行时修改。</summary>
    public long BytesPerSecond
    {
        get => Volatile.Read(ref _bytesPerSecond);
        set => Volatile.Write(ref _bytesPerSecond, Math.Max(0, value));
    }

    public async ValueTask AcquireAsync(int bytes, CancellationToken ct)
    {
        var rate = BytesPerSecond;
        if (rate <= 0) return;
        if (bytes <= 0) return;

        while (true)
        {
            long waitMs;
            lock (_lock)
            {
                var now = Stopwatch.GetTimestamp();
                var elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
                _lastTicks = now;

                // 桶容量不能小于单次要的量。下载是按 128 KB 一块读的，
                // 桶只有 rate*0.25（25 KB/s 时就是 6.4 KB）的话，攒一辈子也攒不够一块，
                // 会死在 while(true) 里——表现就是进度条卡住不动。
                var cap = Math.Max(rate * 0.25, bytes);
                _allowance = Math.Min(_allowance + elapsed * rate, cap);

                if (_allowance >= bytes)
                {
                    _allowance -= bytes;
                    return;
                }

                waitMs = (long)((bytes - _allowance) / rate * 1000) + 1;
            }

            await Task.Delay((int)Math.Clamp(waitMs, 1, 100), ct);
        }
    }
}

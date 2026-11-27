using System.IO;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Rainy75.App.Hid;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal sealed class RealtimeLightingRun : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _lifetime = new();
    private readonly Action<byte[]>? _onFrame;
    private Func<IRealtimeColorSource>? _pendingSwap;
    private volatile AudioBoardControls? _activeAudio;
    private bool _disposed;

    public Task Ready => _ready.Task;
    public Task Completion { get; }

    public RealtimeLightingRun(LegacyDeviceSession device, LegacyKeyboardSnapshot target, byte brightness,
        byte fallbackMode, Func<IRealtimeColorSource> source, AudioBoardControls? audio = null, Action<byte[]>? onFrame = null)
    {
        _activeAudio = audio;
        _onFrame = onFrame;
        Completion = Task.Factory.StartNew(() => Run(device, target, brightness, fallbackMode, source),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Seamlessly hot-swaps the active color source on the realtime thread without exiting firmware 0xFE mode.
    /// </summary>
    public void SwapSource(Func<IRealtimeColorSource> nextSource, AudioBoardControls? nextAudio = null)
    {
        lock (_lifetime)
        {
            if (_disposed) return;
            _activeAudio = nextAudio;
            _pendingSwap = nextSource;
        }
    }

    public void RequestStop()
    {
        lock (_lifetime)
        {
            if (!_disposed)
            {
                _stop.Cancel();
            }
        }
    }

    private void Run(LegacyDeviceSession device, LegacyKeyboardSnapshot target, byte brightness,
        byte fallbackMode, Func<IRealtimeColorSource> openSource)
    {
        var changedMode = false;
        var previousMode = fallbackMode;
        var previousBrightness = brightness;
        var comInitialized = false;
        Exception? failure = null;
        IRealtimeColorSource? source = null;
        try
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0));
            comInitialized = true;
            source = openSource();
            var frame = new byte[LegacyKeyboardProtocol.ColorTableLength];
            var range = source.Fill(frame, 50);
            var clock = Stopwatch.StartNew();
            if (_stop.IsCancellationRequested)
            {
                _ready.TrySetCanceled();
                return;
            }

            Call(async (protocol, snapshot, token) =>
            {
                var settings = await protocol.UpdateSettingsAsync(bytes =>
                {
                    previousMode = bytes[1] == 0xfe ? fallbackMode : bytes[1];
                    previousBrightness = bytes[2];
                    bytes[1] = 0xfe;
                    bytes[2] = _activeAudio is null ? brightness : (byte)4;
                }, token).ConfigureAwait(false);
                return snapshot with { Settings = settings };
            });
            changedMode = true;

            while (!_stop.IsCancellationRequested)
            {
                Call(async (protocol, snapshot, token) =>
                {
                    if (snapshot.LightingMode != 0xfe)
                    {
                        throw new InvalidOperationException("板载模式已改变，实时灯光已停止。");
                    }
                    await protocol.WriteRealtimeRangeAsync(frame, range.Offset, range.Length, token).ConfigureAwait(false);
                    return snapshot;
                });
                _onFrame?.Invoke(frame);
                _ready.TrySetResult();

                var waitMs = Math.Max(0, 50 - (int)clock.ElapsedMilliseconds);
                if (_stop.Token.WaitHandle.WaitOne(waitMs))
                {
                    break;
                }

                // Check for seamless hot-swap request
                Func<IRealtimeColorSource>? swapFactory = null;
                lock (_lifetime)
                {
                    if (_pendingSwap is not null)
                    {
                        swapFactory = _pendingSwap;
                        _pendingSwap = null;
                    }
                }
                if (swapFactory is not null)
                {
                    source.Dispose();
                    source = swapFactory();
                    Array.Clear(frame);
                }

                var elapsedMs = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                range = source.Fill(frame, elapsedMs);
                if (swapFactory is not null) range = FrameRange.Full;
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            source?.Dispose();
            if (changedMode)
            {
                try
                {
                    Call(async (protocol, snapshot, token) =>
                    {
                        var selected = _activeAudio?.Board;
                        var actual = await protocol.ReadSettingsAsync(token).ConfigureAwait(false);
                        if (actual[1] != 0xfe) return snapshot with { Settings = actual };
                        if (selected is { Lighting.Mode: 19 } && !selected.Colors.AsSpan().SequenceEqual(snapshot.CustomColors))
                        {
                            var applied = await protocol.UpdateCustomLightingAsync(selected.Colors, selected.Lighting, token)
                                .ConfigureAwait(false);
                            return snapshot with { Settings = applied.Settings, CustomColors = applied.Colors };
                        }
                        var settings = await protocol.UpdateSettingsAsync(bytes =>
                        {
                            if (bytes[1] != 0xfe) return;
                            bytes[1] = previousMode;
                            bytes[2] = previousBrightness;
                            if (selected is not null && LegacyLightingSettings.Read(bytes) != selected.Lighting)
                                selected.Lighting.Write(bytes);
                        }, token).ConfigureAwait(false);
                        return snapshot with { Settings = settings };
                    });
                }
                catch (Exception error)
                {
                    failure = new IOException("实时灯光已停止，未能确认恢复先前的板载模式。",
                        failure is null ? error : new AggregateException(failure, error));
                }
            }
            if (comInitialized)
            {
                CoUninitialize();
            }

            if (failure is null)
            {
                _ready.TrySetCanceled();
            }
            else
            {
                _ready.TrySetException(failure);
            }
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        void Call(Func<LegacyKeyboardProtocol, LegacyKeyboardSnapshot, CancellationToken, Task<LegacyKeyboardSnapshot>> command)
        {
            device.ApplyAsync(target.UsbRevision, (protocol, snapshot, token) =>
            {
                if (snapshot.ConnectionId != target.ConnectionId)
                {
                    throw new InvalidOperationException("实时灯光连接已改变。");
                }
                return command(protocol, snapshot, token);
            }).GetAwaiter().GetResult();
        }
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (!_disposed)
            {
                _stop.Dispose();
                _disposed = true;
            }
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}

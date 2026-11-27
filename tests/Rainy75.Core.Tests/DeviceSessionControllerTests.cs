using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rainy75.Core;

namespace Rainy75.Core.Tests;

[TestClass]
public sealed class DeviceSessionControllerTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task ConnectedAndDisconnectedNotificationsAreDeliveredInOrder()
    {
        var session = new TestDeviceSession();
        var controller = new DeviceSessionController(session);
        var statuses = Observe(controller);

        try
        {
            controller.Start();
            await session.RunEntered.Task.WaitAsync(WaitLimit);
            session.Emit(DeviceState.Connected);
            session.Emit(DeviceState.Disconnected);

            Assert.AreEqual(DeviceState.Connected, (await ReadStatus(statuses)).State);
            Assert.AreEqual(DeviceState.Disconnected, (await ReadStatus(statuses)).State);
        }
        finally
        {
            await controller.StopAsync().WaitAsync(WaitLimit);
        }

        Assert.AreEqual(DeviceState.Stopped, (await ReadStatus(statuses)).State);
        Assert.IsTrue(session.IsDisposed);
    }

    [TestMethod]
    public async Task StartupFailurePublishesTheOriginalErrorAndAllowsCleanup()
    {
        var error = new InvalidOperationException("Simulated startup failure.");
        var session = new TestDeviceSession(error);
        var controller = new DeviceSessionController(session);
        var statuses = Observe(controller);

        try
        {
            controller.Start();
            var failure = await ReadStatus(statuses);

            Assert.AreEqual(DeviceState.Faulted, failure.State);
            Assert.AreSame(error, failure.Error);
        }
        finally
        {
            await controller.StopAsync().WaitAsync(WaitLimit);
        }

        Assert.AreEqual(DeviceState.Stopped, (await ReadStatus(statuses)).State);
        Assert.IsTrue(session.IsDisposed);
    }

    [TestMethod]
    public async Task StopCancelsPendingWorkAndDiscardsLateNotifications()
    {
        var session = new TestDeviceSession();
        var controller = new DeviceSessionController(session);
        var statuses = Observe(controller);

        controller.Start();

        try
        {
            await session.RunEntered.Task.WaitAsync(WaitLimit);
            var pendingNotification = session.CaptureNotification(DeviceState.Connected);

            var firstStop = controller.StopAsync();
            Assert.AreSame(firstStop, controller.StopAsync());
            pendingNotification(); // Previously captured callbacks can arrive after unsubscription.
            await firstStop.WaitAsync(WaitLimit);

            Assert.AreEqual(DeviceState.Stopped, (await ReadStatus(statuses)).State);
            Assert.IsTrue(session.WasCanceled);
            Assert.IsTrue(session.IsDisposed);
            Assert.IsFalse(session.HasSubscriber);

            session.Emit(DeviceState.Connected);
            pendingNotification();
            Assert.IsFalse(statuses.TryRead(out _));
        }
        finally
        {
            await controller.StopAsync().WaitAsync(WaitLimit);
        }
    }

    private static ChannelReader<DeviceStatus> Observe(DeviceSessionController controller)
    {
        var statuses = Channel.CreateUnbounded<DeviceStatus>();
        controller.StatusChanged += status => statuses.Writer.TryWrite(status);
        return statuses.Reader;
    }

    private static Task<DeviceStatus> ReadStatus(ChannelReader<DeviceStatus> statuses) =>
        statuses.ReadAsync().AsTask().WaitAsync(WaitLimit);

    private sealed class TestDeviceSession(Exception? startupError = null) : IDeviceSession
    {
        public event Action<DeviceStatus>? StatusChanged;
        public TaskCompletionSource RunEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasCanceled { get; private set; }
        public bool IsDisposed { get; private set; }
        public bool HasSubscriber => StatusChanged is not null;

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            RunEntered.SetResult();
            if (startupError is not null)
            {
                throw startupError;
            }

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                WasCanceled = true;
                throw;
            }
        }

        public void Emit(DeviceState state) => StatusChanged?.Invoke(new(state));

        public Action CaptureNotification(DeviceState state)
        {
            var handlers = StatusChanged;
            return () => handlers?.Invoke(new(state));
        }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

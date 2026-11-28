#nullable enable

using System.Reactive.Subjects;
using Ares.Core.Device.Providers;
using Ares.Core.Execution.Safety;
using Ares.Core.Grpc.Services;
using Ares.Core.Grpc.Services.Notifications;
using Ares.Core.Grpc.Services.Safety;
using Ares.Datamodel;
using Ares.Device;
using Ares.Services;
using DynamicData;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Moq;
using Moq.Protected;

namespace Ares.Core.Tests.Grpc;

public class WorkflowServiceTests
{
  [TestCase(true, EmergencyStopStatus.Success)]
  [TestCase(false, EmergencyStopStatus.Error)]
  public async Task EmergencyStopWaitsForSharedSafetyManager(bool success, EmergencyStopStatus expected)
  {
    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var safetyManager = new Mock<IExecutionSafetyManager>();
    safetyManager.Setup(manager => manager.EnterSafeMode()).Returns(gate.Task);
    var service = new AresSafetyManagementService(safetyManager.Object);

    var call = service.RequestEmergencyStop(new EmergencyStopRequest(), null);
    Assert.That(call.IsCompleted, Is.False);
    gate.SetResult(success);
    Assert.That((await call).Status, Is.EqualTo(expected));
  }

  [Test]
  public async Task NotificationStreamsFanOutAndReadStateIsPerCaller()
  {
    var service = new AresNotificationService(new AresNotificationRepo());
    using var stop = new CancellationTokenSource();
    var first = CreateContext(stop.Token);
    var second = CreateContext(stop.Token);
    var firstStream = new RecordingStream();
    var secondStream = new RecordingStream();
    var firstSubscription = service.Subscribe(new SubscriptionRequest(), firstStream, first);
    var secondSubscription = new AresEventService(service).GetNotificationStream(new NotificationRequest(), secondStream, second);

    await service.SendNotification(new AresNotification { UniqueId = "test", Title = "Message" });
    var delivered = await Task.WhenAll(firstStream.Message, secondStream.Message).WaitAsync(TimeSpan.FromSeconds(3));
    Assert.That(delivered.Select(message => message.UniqueId), Is.EqualTo(new[] { "test", "test" }));

    await service.MarkRead(new MarkNotificationReadRequest { NotificationId = "test" }, first);
    var firstHistory = await service.GetUpdatedNotificationList(new Empty(), first);
    var secondHistory = await service.GetUpdatedNotificationList(new Empty(), second);
    Assert.Multiple(() =>
    {
      Assert.That(firstHistory.Notifications.Single().IsRead, Is.True);
      Assert.That(secondHistory.Notifications.Single().IsRead, Is.False);
    });

    await stop.CancelAsync();
    var both = Task.WhenAll(firstSubscription, secondSubscription);
    Assert.CatchAsync<OperationCanceledException>(async () => await both.WaitAsync(TimeSpan.FromSeconds(3)));
    await service.SendNotification(new AresNotification { UniqueId = "after-disconnect" });
    var reconnectHistory = await service.GetUpdatedNotificationList(new Empty(), first);
    Assert.That(reconnectHistory.Notifications.Select(item => item.UniqueId), Is.EqualTo(new[] { "test", "after-disconnect" }));
  }

  [Test]
  public void StateSnapshotTracksNewDevicesAndClearsRemovedDevices()
  {
    using var registry = new SourceCache<IAresDevice, string>(device => device.UniqueId);
    using var state = new Subject<AresStruct>();
    var provider = new Mock<IAresDeviceProvider>();
    provider.Setup(deviceProvider => deviceProvider.Connect()).Returns(registry.Connect());
    var device = new Mock<IAresDevice>();
    device.SetupGet(item => item.UniqueId).Returns("device");
    device.SetupGet(item => item.StateStream).Returns(state);
    using var snapshots = new DeviceStateSnapshots(provider.Object);

    registry.AddOrUpdate(device.Object);
    var sample = new AresStruct { Fields = { { "reading", new AresValue { IntValue = 3 } } } };
    state.OnNext(sample);
    sample.Fields["reading"].IntValue = 4;
    Assert.That(snapshots.Get("device")?.Fields["reading"].IntValue, Is.EqualTo(3));

    registry.RemoveKey("device");
    state.OnNext(sample);
    Assert.That(snapshots.Get("device"), Is.Null);
  }

  private static ServerCallContext CreateContext(CancellationToken cancellationToken)
  {
    var context = new Mock<ServerCallContext>();
    context.Protected().SetupGet<CancellationToken>("CancellationTokenCore").Returns(cancellationToken);
    context.Protected().SetupGet<Metadata>("RequestHeadersCore")
      .Returns(new Metadata { { AresNotificationService.ClientIdHeader, Guid.NewGuid().ToString() } });
    context.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
      .Returns(new Dictionary<object, object> { { "__HttpContext", new DefaultHttpContext() } });
    return context.Object;
  }

  private sealed class RecordingStream : IServerStreamWriter<AresNotification>
  {
    private readonly TaskCompletionSource<AresNotification> _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<AresNotification> Message => _written.Task;
    public WriteOptions? WriteOptions { get; set; }

    public Task WriteAsync(AresNotification message)
    {
      _written.TrySetResult(message);
      return Task.CompletedTask;
    }

    public Task WriteAsync(AresNotification message, CancellationToken cancellationToken)
    {
      cancellationToken.ThrowIfCancellationRequested();
      return WriteAsync(message);
    }
  }
}

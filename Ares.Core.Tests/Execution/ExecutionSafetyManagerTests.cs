using Ares.Core.Device.Repos;
using Ares.Core.Execution;
using Ares.Core.Execution.Safety;
using Ares.Core.Grpc.Services.Safety;
using Ares.Device;
using Ares.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Ares.Core.Tests.Execution;

internal class ExecutionSafetyManagerTests
{
  private AresDeviceRepo _devices;
  private Mock<IExecutionManager> _execution;
  private ExecutionSafetyManager _manager;

  [SetUp]
  public void SetUp()
  {
    _devices = new AresDeviceRepo();
    _execution = new Mock<IExecutionManager>();
    _manager = new ExecutionSafetyManager(_devices, _execution.Object, NullLogger<ExecutionSafetyManager>.Instance);
  }

  [TearDown]
  public void TearDown() => _devices.Dispose();

  [Test]
  public async Task StopsCampaignEvenWithoutDevices()
  {
    Assert.That(await _manager.EnterSafeMode(), Is.True);
    _execution.Verify(manager => manager.Stop(), Times.Once);
  }

  [Test]
  public async Task StopsBeforeDeviceCallsAndDoesNotSerializeThem()
  {
    var stopped = false;
    _execution.Setup(manager => manager.Stop()).Callback(() => stopped = true);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    AddDevice("first", _ =>
    {
      first.SetResult(stopped);
      return release.Task;
    });
    AddDevice("second", _ =>
    {
      second.SetResult(stopped);
      return release.Task;
    });

    var request = _manager.EnterSafeMode();
    try
    {
      var observed = await Task.WhenAll(first.Task, second.Task).WaitAsync(TimeSpan.FromSeconds(3));
      Assert.That(observed, Is.All.True);
      Assert.That(request.IsCompleted, Is.False);
    }
    finally
    {
      release.SetResult();
    }

    Assert.That(await request, Is.True);
    _execution.Verify(manager => manager.Stop(), Times.Once);
  }

  [TestCase(true)]
  [TestCase(false)]
  public async Task DeviceFailureDoesNotSkipCampaignStopOrOtherDevices(bool synchronous)
  {
    var failure = new InvalidOperationException("Device offline");
    AddDevice("offline", _ => synchronous ? throw failure : Task.FromException(failure));
    var healthy = AddDevice("healthy", _ => Task.CompletedTask);

    Assert.That(await _manager.EnterSafeMode(), Is.False);
    _execution.Verify(manager => manager.Stop(), Times.Once);
    healthy.Verify(device => device.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task CampaignStopFailureDoesNotSkipDevices()
  {
    _execution.Setup(manager => manager.Stop()).Throws(new InvalidOperationException());
    var device = AddDevice("device", _ => Task.CompletedTask);

    Assert.That(await _manager.EnterSafeMode(), Is.False);
    device.Verify(item => item.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task UnresponsiveDeviceFailsTheRequestWithoutCancellingItsSafetyAction()
  {
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
    AddDevice("slow", token =>
    {
      started.SetResult(token);
      return pending.Task;
    });

    try
    {
      var request = _manager.EnterSafeMode(TimeSpan.FromMilliseconds(100));
      var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
      Assert.That(await request.WaitAsync(TimeSpan.FromSeconds(3)), Is.False);
      Assert.That(token.IsCancellationRequested, Is.False);
      _execution.Verify(manager => manager.Stop(), Times.Once);
    }
    finally
    {
      pending.SetResult();
    }
  }

  [TestCase(true, EmergencyStopStatus.Success)]
  [TestCase(false, EmergencyStopStatus.Error)]
  public async Task EmergencyStopRpcWaitsForDeviceOutcome(bool success, EmergencyStopStatus expected)
  {
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    AddDevice("device", _ => pending.Task);
    var service = new AresSafetyManagementService(_manager);

    var response = service.RequestEmergencyStop(new EmergencyStopRequest(), null);
    Assert.That(response.IsCompleted, Is.False);
    if(success)
      pending.SetResult();
    else
      pending.SetException(new InvalidOperationException("Device offline"));

    Assert.That((await response.WaitAsync(TimeSpan.FromSeconds(3))).Status, Is.EqualTo(expected));
    _execution.Verify(manager => manager.Stop(), Times.Once);
  }

  private Mock<IAresDevice> AddDevice(string id, Func<CancellationToken, Task> safeMode)
  {
    var device = new Mock<IAresDevice>();
    device.SetupGet(item => item.UniqueId).Returns(id);
    device.Setup(item => item.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(safeMode);
    _devices.AddOrUpdate(device.Object);
    return device;
  }
}

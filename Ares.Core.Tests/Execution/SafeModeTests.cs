using Ares.Core.Device.Remote;
using Ares.Core.Device.Repos;
using Ares.Core.Execution;
using Ares.Core.Execution.Safety;
using Ares.Core.Execution.VersionChecking;
using Ares.Core.Grpc.Services.Safety;
using Ares.Core.Notifications;
using Ares.Datamodel.Device;
using Ares.Datamodel.Device.Remote;
using Ares.Device;
using Ares.Services;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net;
using System.Net.Sockets;

namespace Ares.Core.Tests.Execution;

[TestFixture]
public class SafeModeTests
{
  private Mock<IExecutionManager> _executionManager;
  private Socket _closedPort;

  [SetUp]
  public void SetUp()
  {
    _executionManager = new Mock<IExecutionManager>();

    // Bound but not listening: connections are refused, and nothing else can take the port
    _closedPort = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    _closedPort.Bind(new IPEndPoint(IPAddress.Loopback, 0));
  }

  [TearDown]
  public void TearDown() => _closedPort.Dispose();

  [Test]
  public async Task Remote_Device_Reports_That_It_Could_Not_Enter_Safe_Mode()
  {
    await using var device = CreateOfflineRemoteDevice("Heater");

    var exception = await Assert.ThrowsAsync<RpcException>(() => device.EnterSafeMode(CancellationToken.None));

    Assert.That(exception.StatusCode, Is.EqualTo(StatusCode.Unavailable));
  }

  [Test]
  public async Task Remote_Device_That_Never_Answers_Ends_The_Request_Before_The_Safe_Mode_Timeout()
  {
    // Connections are accepted now, but nothing ever answers them
    _closedPort.Listen();
    await using var device = CreateOfflineRemoteDevice("Heater");

    var exception = await Assert.ThrowsAsync<RpcException>(() => device.EnterSafeMode(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));

    Assert.That(exception.StatusCode, Is.EqualTo(StatusCode.DeadlineExceeded));
  }

  [Test]
  public async Task Emergency_Stop_Stops_The_Campaign_Before_Asking_The_Devices()
  {
    var campaignStopped = false;
    var stoppedWhenAsked = false;
    _executionManager.Setup(manager => manager.EmergencyStop()).Callback(() => { Thread.Sleep(300); campaignStopped = true; });
    var device = CreateDevice("Heater");
    device.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(() => { stoppedWhenAsked = campaignStopped; return Task.CompletedTask; });

    var success = await CreateSafetyManager(device.Object).EnterSafeMode();

    Assert.That((success, stoppedWhenAsked), Is.EqualTo((true, true)));
  }

  [Test]
  public async Task Emergency_Stop_Asks_The_Devices_When_Stopping_The_Campaign_Hangs()
  {
    using var release = new ManualResetEventSlim();
    using var asked = new ManualResetEventSlim();
    _executionManager.Setup(manager => manager.EmergencyStop()).Callback(() => release.Wait(TimeSpan.FromSeconds(20)));
    var device = CreateDevice("Heater");
    device.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(() => { asked.Set(); return Task.CompletedTask; });

    var request = Task.Run(() => CreateSafetyManager(device.Object).EnterSafeMode());
    var deviceAsked = asked.Wait(TimeSpan.FromSeconds(8));
    var success = await request;
    release.Set();

    Assert.That((deviceAsked, success), Is.EqualTo((true, false)));
  }

  [Test]
  public async Task Emergency_Stop_Fails_When_A_Remote_Device_Is_Offline()
  {
    await using var offline = CreateOfflineRemoteDevice("Heater");
    var reachable = CreateDevice("Pump");

    var success = await CreateSafetyManager(offline, reachable.Object).EnterSafeMode();

    Assert.That(success, Is.False);
    reachable.Verify(device => device.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
    _executionManager.Verify(manager => manager.EmergencyStop(), Times.Once);
  }

  [Test]
  public async Task Emergency_Stop_Asks_The_Other_Devices_When_One_Throws_Right_Away()
  {
    var broken = CreateDevice("Heater");
    broken.Setup(device => device.EnterSafeMode(It.IsAny<CancellationToken>())).Throws(new InvalidOperationException("broken"));
    var reachable = CreateDevice("Pump");

    var success = await CreateSafetyManager(broken.Object, reachable.Object).EnterSafeMode();

    Assert.That(success, Is.False);
    reachable.Verify(device => device.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
    _executionManager.Verify(manager => manager.EmergencyStop(), Times.Once);
  }

  [Test]
  public async Task Emergency_Stop_Does_Not_Wait_Forever_For_A_Silent_Device()
  {
    var silent = CreateDevice("Heater");
    silent.Setup(device => device.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(new TaskCompletionSource().Task);

    var success = await CreateSafetyManager(silent.Object).EnterSafeMode().WaitAsync(TimeSpan.FromSeconds(30));

    Assert.That(success, Is.False);
    _executionManager.Verify(manager => manager.EmergencyStop(), Times.Once);
  }

  [Test]
  public async Task Emergency_Stop_Is_Not_Held_Up_By_A_Blocking_Device()
  {
    using var release = new ManualResetEventSlim();
    using var otherAsked = new ManualResetEventSlim();
    using var campaignStopped = new ManualResetEventSlim();
    var blocking = CreateDevice("Heater");
    blocking.Setup(device => device.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(() => { release.Wait(); return Task.CompletedTask; });
    var other = CreateDevice("Pump");
    other.Setup(device => device.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(() => { otherAsked.Set(); return Task.CompletedTask; });
    _executionManager.Setup(manager => manager.EmergencyStop()).Callback(campaignStopped.Set);

    var request = Task.Run(() => CreateSafetyManager(blocking.Object, other.Object).EnterSafeMode());
    var asked = otherAsked.Wait(TimeSpan.FromSeconds(5));
    var stopped = campaignStopped.Wait(TimeSpan.FromSeconds(5));
    release.Set();
    await request;

    Assert.That((asked, stopped), Is.EqualTo((true, true)));
  }

  [Test]
  public async Task Emergency_Stop_Still_Waits_For_The_Devices_When_The_Campaign_Cannot_Be_Stopped()
  {
    _executionManager.Setup(manager => manager.EmergencyStop()).Throws(new InvalidOperationException("broken"));
    var answer = new TaskCompletionSource();
    var device = CreateDevice("Heater");
    device.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(answer.Task);

    var request = CreateSafetyManager(device.Object).EnterSafeMode();
    var answeredEarly = request.IsCompleted;
    answer.SetResult();

    Assert.That(answeredEarly, Is.False);
    Assert.That(await request, Is.False);
  }

  [Test]
  public async Task Emergency_Stop_Succeeds_When_All_Devices_Answer()
  {
    var success = await CreateSafetyManager(CreateDevice("Heater").Object, CreateDevice("Pump").Object).EnterSafeMode();

    Assert.That(success, Is.True);
    _executionManager.Verify(manager => manager.EmergencyStop(), Times.Once);
  }

  [TestCase(true, EmergencyStopStatus.Success)]
  [TestCase(false, EmergencyStopStatus.Error)]
  public async Task Remote_Emergency_Stop_Request_Reports_The_Real_Result(bool success, EmergencyStopStatus expected)
  {
    var safetyManager = new Mock<IExecutionSafetyManager>();
    safetyManager.Setup(manager => manager.EnterSafeMode()).ReturnsAsync(success);

    var response = await new AresSafetyManagementService(safetyManager.Object).RequestEmergencyStop(new EmergencyStopRequest(), null);

    Assert.That(response.Status, Is.EqualTo(expected));
  }

  private ExecutionSafetyManager CreateSafetyManager(params IAresDevice[] devices)
  {
    var repo = new Mock<IAresDeviceRepo>();
    repo.Setup(value => value.GetAll()).Returns(devices);
    repo.Setup(value => value.GetEnumerator()).Returns(() => devices.AsEnumerable().GetEnumerator());
    return new ExecutionSafetyManager(repo.Object, _executionManager.Object, NullLogger<ExecutionSafetyManager>.Instance);
  }

  private static Mock<IAresDevice> CreateDevice(string name)
  {
    var device = new Mock<IAresDevice>();
    device.SetupGet(value => value.Name).Returns(name);
    device.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    return device;
  }

  private RemoteDevice CreateOfflineRemoteDevice(string name)
  {
    var info = new RemoteConnectionInfo
    {
      ConnectionInfo = new DeviceConnectionInfo { DeviceName = name, DeviceId = name },
      Address = $"http://127.0.0.1:{((IPEndPoint)_closedPort.LocalEndPoint).Port}"
    };

    return new RemoteDevice(info, NullLogger<RemoteDevice>.Instance, Mock.Of<INotificationHandler>(), Mock.Of<IDatamodelVersionValidator>());
  }
}

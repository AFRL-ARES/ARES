using Ares.Core.Device.Repos;
using Ares.Device;
using Microsoft.Extensions.Logging;

namespace Ares.Core.Execution.Safety;

public class ExecutionSafetyManager : IExecutionSafetyManager
{
  private readonly IAresDeviceRepo _deviceRepo;
  private readonly ILogger<ExecutionSafetyManager> _logger;
  private readonly IExecutionManager _executionManager;
  
  public ExecutionSafetyManager(IAresDeviceRepo deviceRepo,
    IExecutionManager executionManager,
    ILogger<ExecutionSafetyManager> logger)
  {
    _deviceRepo = deviceRepo;
    _executionManager = executionManager;
    _logger = logger;
  }

  public Task<bool> EnterSafeMode() => EnterSafeMode(TimeSpan.FromSeconds(10));

  internal async Task<bool> EnterSafeMode(TimeSpan deviceTimeout)
  {
    var stopRequested = true;
    try
    {
      _executionManager.Stop();
    }
    catch(Exception ex)
    {
      _logger.LogError(ex, "Failed to request campaign cancellation during emergency stop.");
      stopRequested = false;
    }

    try
    {
      var attempts = _deviceRepo.GetAll().Select(device => WaitForSafeMode(device, deviceTimeout));
      var results = await Task.WhenAll(attempts);
      return stopRequested && results.All(success => success);
    }
    catch(Exception ex)
    {
      _logger.LogError(ex, "Failed to process emergency stop for registered devices.");
      return false;
    }
  }

  private async Task<bool> WaitForSafeMode(IAresDevice device, TimeSpan timeout)
  {
    // A driver can block before returning a Task. Limit our wait without aborting its safety action.
    var attempt = Task.Run(() => TryEnterSafeMode(device));
    try
    {
      return await attempt.WaitAsync(timeout);
    }
    catch(TimeoutException)
    {
      _logger.LogError("Device {DeviceId} did not confirm safe mode within {Timeout}.", device.UniqueId, timeout);
      return false;
    }
  }

  private async Task<bool> TryEnterSafeMode(IAresDevice device)
  {
    try
    {
      await device.EnterSafeMode();
      return true;
    }
    catch(Exception ex)
    {
      _logger.LogError(ex, "Failed to enter safe mode on device {DeviceId}.", device.UniqueId);
      return false;
    }
  }
}

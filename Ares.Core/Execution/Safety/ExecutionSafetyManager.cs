using Ares.Core.Device.Repos;
using Microsoft.Extensions.Logging;

namespace Ares.Core.Execution.Safety;

public class ExecutionSafetyManager : IExecutionSafetyManager
{
  private static readonly TimeSpan CampaignStopTimeout = TimeSpan.FromSeconds(2);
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

  public async Task<bool> EnterSafeMode()
  {
    try
    {
      // The campaign goes first, so that it doesn't send commands to a device that is entering safe mode
      var campaignStopped = await TryStopCampaign();
      var failedDevices = await _deviceRepo.GetAll().EnterSafeModeOnAll(_logger);

      if(failedDevices.Count > 0)
        _logger.LogCritical("FAILED TO PUT ALL DEVICES INTO SAFE MODE! These devices reported an error or didn't answer: {devices}", string.Join(", ", failedDevices));

      if(!campaignStopped || failedDevices.Count > 0)
        return false;

      _logger.LogCritical("Successfully Put All Devices Into Safe Mode!");
      return true;
    }

    catch(Exception ex)
    {
      _logger.LogCritical("FAILED TO ENTER SAFE MODE! REASON: {message}", ex.Message);
      return false;
    }
  }

  // The devices must be asked to enter safe mode even when this fails or hangs.
  // EmergencyStop runs the cancellation callbacks of the running commands, so a device driver can hold it up.
  private async Task<bool> TryStopCampaign()
  {
    try
    {
      await Task.Run(_executionManager.EmergencyStop).WaitAsync(CampaignStopTimeout);
      return true;
    }

    catch(Exception ex)
    {
      _logger.LogCritical(ex, "FAILED TO STOP THE RUNNING CAMPAIGN!");
      return false;
    }
  }
}

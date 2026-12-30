using Ares.Core.Device.Repos;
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

  public async Task<bool> EnterSafeMode()
  {
    try
    {
      var safeModeRequests = _deviceRepo.GetAll().EnterSafeModeOnAll(_logger);
      var campaignStopped = TryStopCampaign();
      var failedDevices = await safeModeRequests;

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

  // A failure here must not hide which devices failed to enter safe mode
  private bool TryStopCampaign()
  {
    try
    {
      _executionManager.EmergencyStop();
      return true;
    }

    catch(Exception ex)
    {
      _logger.LogCritical(ex, "FAILED TO STOP THE RUNNING CAMPAIGN!");
      return false;
    }
  }
}

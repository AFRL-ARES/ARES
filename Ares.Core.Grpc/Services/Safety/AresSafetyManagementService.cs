using Ares.Core.Execution.Safety;
using Ares.Services;
using Grpc.Core;
using System.Threading.Tasks;

namespace Ares.Core.Grpc.Services.Safety;

public class AresSafetyManagementService(IExecutionSafetyManager safetyManager) : AresSafetyService.AresSafetyServiceBase
{
  public override async Task<EmergencyStopResponse> RequestEmergencyStop(EmergencyStopRequest request, ServerCallContext? context)
  {
    var success = await safetyManager.EnterSafeMode();
    return new EmergencyStopResponse
    {
      Status = success ? EmergencyStopStatus.Success : EmergencyStopStatus.Error,
      StatusMessage = success
        ? "ARES entered safe mode and requested campaign stop."
        : "ARES failed to enter safe mode."
    };
  }
}

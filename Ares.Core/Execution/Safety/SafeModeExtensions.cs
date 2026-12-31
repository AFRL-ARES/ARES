using Ares.Device;
using Microsoft.Extensions.Logging;

namespace Ares.Core.Execution.Safety;

internal static class SafeModeExtensions
{
  private static readonly TimeSpan SafeModeTimeout = TimeSpan.FromSeconds(10);

  /// <summary>
  /// Asks all devices at the same time to enter safe mode. A device that fails or doesn't answer doesn't keep the others from being asked.
  /// </summary>
  /// <returns>The names of the devices that reported an error or didn't answer in time</returns>
  internal static async Task<List<string>> EnterSafeModeOnAll(this IEnumerable<IAresDevice> devices, ILogger logger)
  {
    var results = await Task.WhenAll(devices.Select(async device => (device.Name, Success: await TryEnterSafeMode(device, logger))));
    return results.Where(result => !result.Success).Select(result => result.Name).ToList();
  }

  private static async Task<bool> TryEnterSafeMode(IAresDevice device, ILogger logger)
  {
    try
    {
      // Task.Run and the timeout keep a device that blocks or never answers from holding up the caller and the other devices
      await Task.Run(() => device.EnterSafeMode()).WaitAsync(SafeModeTimeout);
      return true;
    }
    catch(Exception e)
    {
      logger.LogCritical(e, "DEVICE {Device} FAILED TO ENTER SAFE MODE", device.Name);
      return false;
    }
  }
}

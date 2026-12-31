using System.Threading.Tasks;
using Ares.Core.Settings;
using Ares.Datamodel;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public sealed class SystemSettingsService(ISystemSettingsManager settings) : AresSystemSettings.AresSystemSettingsBase
{
  public override async Task<AresGeneralSettingsConfig> GetGeneral(Empty request, ServerCallContext context)
    => await settings.GetAresGeneralSettings() ?? new AresGeneralSettingsConfig();

  public override async Task<Empty> SetGeneral(AresGeneralSettingsConfig request, ServerCallContext context)
  {
    await settings.UpdateAresGeneralSettings(request);
    return new Empty();
  }

  public override async Task<ErrorHandlingSettings> GetErrorHandling(Empty request, ServerCallContext context)
    => new() { Configurations = { await settings.GetCurrentErrorHandlingSettings() } };

  public override async Task<Empty> SetErrorHandling(ErrorHandlingSettings request, ServerCallContext context)
  {
    await settings.UpdateErrorHandlingSettings([.. request.Configurations]);
    return new Empty();
  }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using AresScriptingService=Ares.Core.Grpc.Services.AresScriptingService;
using DeviceStateExportService=Ares.Core.Grpc.Services.DeviceStateExportService;

namespace UI.Infrastructure.Grpc;

public static class ServiceMapper
{
  public static void MapAresServices(this IEndpointRouteBuilder routeBuilder, Action<IEndpointConventionBuilder>? configure = null)
  {
    Configure(routeBuilder.MapGrpcService<DeviceStateExportService>());
    Configure(routeBuilder.MapGrpcService<AresScriptingService>());
    void Configure(IEndpointConventionBuilder endpoint) => configure?.Invoke(endpoint);
  }
}

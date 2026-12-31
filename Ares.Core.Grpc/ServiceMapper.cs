using Ares.Core.Grpc.Services;
using Ares.Core.Grpc.Services.Notifications;
using Ares.Core.Grpc.Services.Safety;
using Microsoft.AspNetCore.Builder;
using System;
using Microsoft.AspNetCore.Routing;

namespace Ares.Core.Grpc;

public static class ServiceMapper
{
  public static void MapCoreAresServices(this IEndpointRouteBuilder routeBuilder, Action<IEndpointConventionBuilder>? configure = null)
  {
    Configure(routeBuilder.MapGrpcService<DevicesService>());
    Configure(routeBuilder.MapGrpcService<AresServerInfoService>());
    Configure(routeBuilder.MapGrpcService<AresNotificationService>());
    Configure(routeBuilder.MapGrpcService<AutomationService>());
    Configure(routeBuilder.MapGrpcService<HealthCheckService>());
    Configure(routeBuilder.MapGrpcService<PlannerService>());
    Configure(routeBuilder.MapGrpcService<ValidationService>());
    Configure(routeBuilder.MapGrpcService<AnalyzerService>());
    Configure(routeBuilder.MapGrpcService<VisualizerService>());
    Configure(routeBuilder.MapGrpcService<AnalysisService>());
    Configure(routeBuilder.MapGrpcService<AresSafetyManagementService>());
    Configure(routeBuilder.MapGrpcService<AresDriverService>());
    Configure(routeBuilder.MapGrpcService<AresEventService>());
    Configure(routeBuilder.MapGrpcService<CustomCommandsService>());
    Configure(routeBuilder.MapGrpcService<DataExplorerService>());
    Configure(routeBuilder.MapGrpcService<ChartConfigurationsService>());
    Configure(routeBuilder.MapGrpcService<SilaDevicesService>());
    Configure(routeBuilder.MapGrpcService<SystemSettingsService>());

    void Configure(IEndpointConventionBuilder endpoint) => configure?.Invoke(endpoint);
  }
}

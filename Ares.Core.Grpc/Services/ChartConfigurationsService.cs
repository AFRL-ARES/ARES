using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Ares.Core.Visualization;
using Ares.Core.Visualization.Managers;
using Ares.Core.Visualization.Providers;
using Ares.Datamodel.Visualizing.Local;
using Ares.Datamodel.Visualizing.Remote;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public sealed class ChartConfigurationsService(
  IDeviceVisualizationConfigProvider local,
  IRemoteVisualizationConfigProvider remote,
  IVisualizationConfigManager localManager,
  IRemoteVisualizationConfigManager remoteManager,
  IRemoteVisualizationDataProvider output) : AresChartConfigurations.AresChartConfigurationsBase
{
  public override Task<LocalChartConfigurations> ListLocal(Empty request, ServerCallContext context)
    => Task.FromResult(new LocalChartConfigurations { Configurations = { local } });

  public override async Task<ResourceId> CreateLocal(CreateLocalChartRequest request, ServerCallContext context)
  {
    if(request.Paths.Count == 0)
      throw new RpcException(new Status(StatusCode.InvalidArgument, "At least one visualization path is required."));
    var id = await localManager.AddDeviceVisualization([.. request.Paths], request.Style);
    return Created(id);
  }

  public override async Task<Empty> UpdateLocal(DeviceVisualizationConfig request, ServerCallContext context)
  {
    RequireId(request.UniqueId);
    await localManager.UpdateDeviceVisualization(request.UniqueId, request);
    return new Empty();
  }

  public override async Task<Empty> DeleteLocal(ResourceId request, ServerCallContext context)
  {
    RequireId(request.Id);
    await localManager.Remove(request.Id);
    return new Empty();
  }

  public override Task<RemoteChartConfigurations> ListRemote(Empty request, ServerCallContext context)
    => Task.FromResult(new RemoteChartConfigurations { Configurations = { remote } });

  public override async Task<ResourceId> CreateRemote(RemoteVisualizationConfig request, ServerCallContext context)
  {
    RequireSource(request.VisualizerId, request.RequestedVisual);
    var id = await remoteManager.Add(request);
    return Created(id);
  }

  public override async Task<Empty> UpdateRemote(RemoteVisualizationConfig request, ServerCallContext context)
  {
    RequireId(request.UniqueId);
    RequireSource(request.VisualizerId, request.RequestedVisual);
    await remoteManager.Update(request);
    return new Empty();
  }

  public override async Task<Empty> DeleteRemote(ResourceId request, ServerCallContext context)
  {
    RequireId(request.Id);
    await remoteManager.Remove(request.Id);
    return new Empty();
  }

  public override Task<LatestVisualizationOutput> GetLatestOutput(VisualizationSource request, ServerCallContext context)
  {
    RequireSource(request.VisualizerId, request.RequestedVisual);
    var current = output.Get(request.VisualizerId, request.RequestedVisual);
    return Task.FromResult(new LatestVisualizationOutput { Output = current is null ? null : ToOutput(current) });
  }

  public override Task WatchOutput(VisualizationSource request, IServerStreamWriter<VisualizationOutput> stream, ServerCallContext context)
  {
    RequireSource(request.VisualizerId, request.RequestedVisual);
    var snapshots = output.Connect()
      .Select(_ => output.Get(request.VisualizerId, request.RequestedVisual))
      .OfType<LatestRemoteVisualization>()
      .DistinctUntilChanged()
      .Select(ToOutput);
    return GrpcStreams.WriteAsync(snapshots, stream, context.CancellationToken);
  }

  private static VisualizationOutput ToOutput(LatestRemoteVisualization item)
    => new()
    {
      VisualizerId = item.VisualizerId,
      RequestedVisual = item.RequestedVisual,
      ChartJson = item.ChartJson,
      GeneratedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(item.GeneratedAt, DateTimeKind.Utc)),
      VisualizerName = item.VisualizerName
    };

  private static ResourceId Created(string? id)
    => id is null
      ? throw new RpcException(new Status(StatusCode.Internal, "The chart configuration could not be saved."))
      : new ResourceId { Id = id };

  private static void RequireId(string id)
  {
    if(string.IsNullOrWhiteSpace(id))
      throw new RpcException(new Status(StatusCode.InvalidArgument, "A chart configuration ID is required."));
  }

  private static void RequireSource(string visualizerId, string requestedVisual)
  {
    if(string.IsNullOrWhiteSpace(visualizerId) || string.IsNullOrWhiteSpace(requestedVisual))
      throw new RpcException(new Status(StatusCode.InvalidArgument, "Select a visualizer and a chart."));
  }
}

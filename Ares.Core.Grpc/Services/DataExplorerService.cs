using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ares.Core.DataManagement.DataMappers;
using Ares.Core.Device.Repos;
using Ares.Datamodel;
using Ares.Datamodel.Device;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;

namespace Ares.Core.Grpc.Services;

public sealed class DataExplorerService(
  IDbContextFactory<CoreDatabaseContext> contexts,
  IAresDeviceRepo devices,
  CampaignDatasetGenerator campaignDatasets,
  DeviceStateDatasetGenerator stateDatasets) : AresDataExplorer.AresDataExplorerBase
{
  public override async Task<DataExplorerFilters> GetFilters(Empty request, ServerCallContext context)
  {
    await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
    var ids = await db.Set<DeviceState>().Select(state => state.DeviceId).Distinct().ToArrayAsync(context.CancellationToken);
    var campaigns = await db.CampaignExecutionSummaries.AsNoTracking().IgnoreAutoIncludes()
      .Select(summary => new
      {
        summary.UniqueId,
        summary.CampaignName,
        summary.ExecutionInfo,
        ExperimentCount = summary.ExperimentSummaries.Count
      }).ToArrayAsync(context.CancellationToken);

    var response = new DataExplorerFilters();
    response.Devices.AddRange(ids.Select(id =>
    {
      var device = devices.FirstOrDefault(candidate => candidate.UniqueId == id);
      return new DataExplorerDevice { Id = id, Name = device?.Name ?? id, Type = device?.Type ?? "Unknown" };
    }).OrderBy(device => device.Name).ThenBy(device => device.Id));
    response.Campaigns.AddRange(campaigns.OrderByDescending(campaign => campaign.ExecutionInfo?.TimeStarted?.ToDateTime())
      .Select(campaign => new DataExplorerCampaign
      {
        Summary = new CampaignExecutionSummaryMetadata
        {
          SummaryId = campaign.UniqueId,
          CampaignName = campaign.CampaignName,
          CompletionTime = campaign.ExecutionInfo?.TimeFinished,
          NumExperiments = campaign.ExperimentCount
        },
        StartTime = campaign.ExecutionInfo?.TimeStarted,
        Timezone = campaign.ExecutionInfo?.Timezone ?? ""
      }));
    return response;
  }

  public override async Task GetCampaignDatasets(
    CampaignDatasetsRequest request, IServerStreamWriter<DatasetChunk> stream, ServerCallContext context)
  {
    if(string.IsNullOrWhiteSpace(request.SummaryId))
      throw new RpcException(new Status(StatusCode.InvalidArgument, "A campaign summary ID is required."));
    await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
    if(!await db.CampaignExecutionSummaries.AnyAsync(summary => summary.UniqueId == request.SummaryId, context.CancellationToken))
      throw new RpcException(new Status(StatusCode.NotFound, "Campaign summary not found."));

    var datasets = await campaignDatasets.GenerateAsync(request.SummaryId, context.CancellationToken);
    await WriteDatasets(datasets, stream, context.CancellationToken);
  }

  public override async Task GetDeviceStateDatasets(
    DeviceStateDatasetsRequest request, IServerStreamWriter<DatasetChunk> stream, ServerCallContext context)
  {
    var filter = request.Filter ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "A device state filter is required."));
    if(filter.Start is not null && filter.End is not null && filter.Start.ToDateTime() > filter.End.ToDateTime())
      throw new RpcException(new Status(StatusCode.InvalidArgument, "Start must precede end."));
    var datasets = await stateDatasets.GenerateAsync(filter, context.CancellationToken);
    var projected = request.Layout switch
    {
      DeviceStateDatasetLayout.Separate => datasets,
      DeviceStateDatasetLayout.Long => [await DeviceStateLongDatasetProjector.ProjectAsync(datasets, context.CancellationToken)],
      DeviceStateDatasetLayout.Wide => [await DeviceStateWideDatasetProjector.ProjectAsync(datasets, context.CancellationToken)],
      _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown device state dataset layout."))
    };
    await WriteDatasets(projected, stream, context.CancellationToken);
  }

  internal static async Task WriteDatasets(
    IReadOnlyList<AresDataset> datasets, IServerStreamWriter<DatasetChunk> stream, CancellationToken cancellationToken)
  {
    const int maxBatchBytes = 512 * 1024;
    const int maxBatchRows = 256;
    for(var index = 0; index < datasets.Count; index++)
    {
      var dataset = datasets[index];
      var header = new AresDataset { Name = dataset.Name, Columns = { dataset.Columns }, Metadata = { dataset.Metadata } };
      if(dataset.HasUniqueId)
        header.UniqueId = dataset.UniqueId;
      await stream.WriteAsync(new DatasetChunk { DatasetIndex = index, Header = header }, cancellationToken);

      var batch = new DatasetRows();
      var bytes = 0;
      foreach(var row in dataset.Rows)
      {
        cancellationToken.ThrowIfCancellationRequested();
        var rowBytes = row.CalculateSize() + 6;
        if(batch.Rows.Count == maxBatchRows || (batch.Rows.Count > 0 && bytes + rowBytes > maxBatchBytes))
        {
          await stream.WriteAsync(new DatasetChunk { DatasetIndex = index, Rows = batch }, cancellationToken);
          batch = new DatasetRows();
          bytes = 0;
        }
        batch.Rows.Add(row);
        bytes += rowBytes;
      }
      if(batch.Rows.Count > 0)
        await stream.WriteAsync(new DatasetChunk { DatasetIndex = index, Rows = batch }, cancellationToken);
    }
  }
}

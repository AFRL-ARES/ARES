using System;
using System.Linq;
using System.Text.Json;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ares.Core.Campaigns;
using Ares.Datamodel;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public partial class AutomationService
{
  public override async Task<LatestPlanningTransactions> GetLatestPlanningTransactions(Empty request, ServerCallContext context)
  {
    var response = new LatestPlanningTransactions();
    var groups = await GetLatestPlanningTransactions().WaitAsync(context.CancellationToken);
    foreach(var group in groups)
    {
      if(group is null)
        continue;
      var transactions = group.ToArray();
      if(transactions.Length != 0)
        response.Groups.Add(new PlannerTransactionGroup { PlannerId = transactions[0].PlannerId, Transactions = { transactions } });
    }
    return response;
  }

  public override async Task<LatestAnalyzerTransactions> GetLatestAnalyzerTransactions(Empty request, ServerCallContext context)
    => new() { Transactions = { await GetLatestAnalyzerTransactions().WaitAsync(context.CancellationToken) } };

  public override Task<BoolValue> GetAchieveAllStopConditions(Empty request, ServerCallContext context)
    => Task.FromResult(new BoolValue { Value = _executionManager.AchieveAllStopConditions });

  public override Task<Empty> SetAchieveAllStopConditions(BoolValue request, ServerCallContext context)
  {
    SetAchieveAllStopConditions(request.Value);
    return Task.FromResult(new Empty());
  }

  public override Task<Empty> ClearStopConditions(Empty request, ServerCallContext context)
  {
    _executionManager.CampaignStopConditions.Clear();
    return Task.FromResult(new Empty());
  }

  public override Task<LatestCompletedExperiment> GetLatestCompletedExperiment(Empty request, ServerCallContext context)
    => Task.FromResult(new LatestCompletedExperiment { Summary = _executionReportStore.LatestCompletedExperiment });

  public override Task WatchCompletedExperiments(Empty request, IServerStreamWriter<ExperimentExecutionSummary> stream, ServerCallContext context)
    => GrpcStreams.WriteAsync(_executionReportStore.CompletedExperimentObservable.OfType<ExperimentExecutionSummary>(), stream, context.CancellationToken);

  public override async Task<ImportCampaignTemplateResponse> ImportCampaignTemplate(ImportCampaignTemplateRequest request, ServerCallContext context)
  {
    try
    {
      var result = await _campaignTemplateTransferService.ImportAsync(request.Json, context?.CancellationToken ?? CancellationToken.None);
      return new ImportCampaignTemplateResponse { Template = result.Template, Warnings = { result.Warnings } };
    }
    catch(CampaignTemplateImportException error)
    {
      var code = error.InnerException is null or JsonException or NotSupportedException
        ? StatusCode.InvalidArgument
        : StatusCode.Internal;
      throw new RpcException(new Status(code, error.Message));
    }
  }

  public override async Task<ExportCampaignTemplateResponse> ExportCampaignTemplate(CampaignRequest request, ServerCallContext context)
  {
    var template = await GetCampaignTemplate(request, context)
      ?? throw new RpcException(new Status(StatusCode.NotFound, "Campaign template not found."));
    var result = await _campaignTemplateTransferService.ExportAsync(template.UniqueId, context.CancellationToken)
      ?? throw new RpcException(new Status(StatusCode.NotFound, "Campaign template not found."));
    return new ExportCampaignTemplateResponse { Json = result.Json, FileName = result.SuggestedFileName };
  }
}

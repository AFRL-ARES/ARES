using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ares.Datamodel.Analyzing;
using RemoteAnalysisRequest = Ares.Datamodel.Analyzing.Remote.AnalysisRequest;
using Ares.Core.Analyzing;
using Ares.Datamodel;
using Ares.Services;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public class AnalysisService : AresAnalysisService.AresAnalysisServiceBase
{
  private readonly IAnalyzerRepo _analyzerRepo;

  public AnalysisService(IAnalyzerRepo analyzerRepo)
  {
    _analyzerRepo = analyzerRepo;
  }

  public override async Task<Analysis> Analyze(AnalysisRequest request, ServerCallContext? context)
  {
    var analyzer = string.IsNullOrEmpty(request.AnalyzerId)
      ? _analyzerRepo.GetDefaultAnalyzer()
      : _analyzerRepo.GetAnalyzerById(request.AnalyzerId);
    if(analyzer is null)
      throw new RpcException(new Status(StatusCode.NotFound, "Analyzer not found."));
    if(request.Inputs is null)
      throw new RpcException(new Status(StatusCode.InvalidArgument, "Analysis inputs are required."));

    var cancellationToken = context?.CancellationToken ?? CancellationToken.None;
    var remoteRequest = new RemoteAnalysisRequest { Inputs = request.Inputs };
    var result = request.Settings is null
      ? await analyzer.Analyze(remoteRequest, cancellationToken)
      : await analyzer.Analyze(remoteRequest, request.Settings, cancellationToken);
    var value = result.Objectives.Select(objective => objective.ObjectiveValue).FirstOrDefault(value =>
      value is { KindCase: AresValue.KindOneofCase.NumberValue or AresValue.KindOneofCase.FloatValue or AresValue.KindOneofCase.IntValue });
    var response = new Analysis { AnalysisOutcome = result.AnalysisOutcome };
    if(result.HasErrorString)
      response.ErrorString = result.ErrorString;
    if(value is not null)
    {
      response.Result = value.KindCase switch
      {
        AresValue.KindOneofCase.NumberValue => (float)value.NumberValue,
        AresValue.KindOneofCase.FloatValue => (float)value.FloatValue,
        AresValue.KindOneofCase.IntValue => value.IntValue,
        _ => throw new InvalidOperationException("The objective does not have a numeric value.")
      };
    }
    else if(result.Objectives.Count > 0 && result.AnalysisOutcome == Outcome.Success)
    {
      response.AnalysisOutcome = Outcome.Warning;
      response.ErrorString = "The analyzer returned no objective representable by the legacy numeric result.";
    }
    return response;
  }

  public override async Task<AnalyzerParametersResponse> GetAnalyzerParameters(AnalyzerParametersRequest request, ServerCallContext? context)
  {
    var analyzer = _analyzerRepo.GetAnalyzerById(request.AnalyzerId) ?? _analyzerRepo.GetDefaultAnalyzer();

    var analysisSchema = await analyzer.GetParameters();
    var response = new AnalyzerParametersResponse
    {
      AnalysisSchema = analysisSchema
    };

    return response;
  }

  public override async Task<ValidationResult> ValidateInputs(InputValidationRequest request, ServerCallContext? context)
  {
    var analyzer = _analyzerRepo.GetAnalyzerById(request.AnalyzerId) ?? _analyzerRepo.GetDefaultAnalyzer();

    var validation = await analyzer.ValidateInputs(request.InputSchema);

    var validationResult = new ValidationResult
    {
      Success = validation.Success
    };
    validationResult.Messages.AddRange(validation.Messages);

    return validationResult;
  }
}

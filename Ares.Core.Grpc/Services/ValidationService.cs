using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Ares.Core.Analyzing;
using Ares.Core.Device.Providers;
using Ares.Datamodel.Device;
using Ares.Core.Execution.Extensions;
using Ares.Core.Validation.Campaign;
using Ares.Core.Validation.Validators;
using Ares.Datamodel.Templates;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public class ValidationService : AresValidation.AresValidationBase
{
  private readonly IEnumerable<ICampaignValidator> _validators;
  readonly IAnalyzerRepo _analyzerRepo;
  private readonly IAresDeviceProvider _devices;

  public ValidationService(IEnumerable<ICampaignValidator> validators, IAnalyzerRepo analyzerRepo, IAresDeviceProvider devices)
  {
    _analyzerRepo = analyzerRepo;
    _validators = validators;
    _devices = devices;
  }

  public override async Task<ValidationResponse> ValidateAnalyzerSelection(AnalyzerValidationRequest request, ServerCallContext? context)
  {
    var analyzer = _analyzerRepo.GetAnalyzerById(request.AnalyzerId);
    if(request.ExperimentTemplate is null)
      throw new InvalidOperationException("No command metadata specified");

    if(analyzer is null)
      throw new InvalidOperationException($"Could not find analyzer with id {request.AnalyzerId} to validate {request.ExperimentTemplate.Name}");

    var response = new ValidationResponse();

    if(!request.ExperimentTemplate.GetAllOutputCommands().Any())
    {
      response.Success = false;
      response.Messages.Add("The experiment does not have any output commands defined");
      return response;
    }

    var result = await GoodAnalyzerValidator.Validate(request.ExperimentTemplate, null, _analyzerRepo);
    response.Success = result.Success;
    response.Messages.AddRange(result.Messages);

    return response;
  }

  public override async Task<ValidationResponse> ValidateFullCampaign(CampaignTemplate request, ServerCallContext? context)
  {
    var validatorResponses = await Task.WhenAll(_validators.Select(validator => validator.Validate(request)));
    var response = new ValidationResponse
    {
      Success = validatorResponses.All(result => result.Success)
    };

    response.Messages.AddRange(validatorResponses.SelectMany(result => result.Messages));

    return response;
  }

  public override Task<ValidationResponse> ValidateRegisteredDevices(Empty request, ServerCallContext? context)
  {
    var response = new ValidationResponse();
    foreach(var device in _devices.GetAllDevices())
    {
      context?.CancellationToken.ThrowIfCancellationRequested();
      if(string.IsNullOrWhiteSpace(device.UniqueId))
        response.Messages.Add($"Device '{device.Name}' has no ID.");
      if(device.Status.OperationalState != OperationalState.Active)
        response.Messages.Add($"Device '{device.Name}' is {device.Status.OperationalState}: {device.Status.Message}");
    }
    response.Success = response.Messages.Count == 0;
    return Task.FromResult(response);
  }
}

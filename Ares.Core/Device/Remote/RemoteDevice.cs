using System.Collections.Concurrent;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Ares.Core.Execution.VersionChecking;
using Ares.Core.Notifications;
using Ares.Datamodel;
using Ares.Datamodel.Device;
using Ares.Datamodel.Device.Remote;
using Ares.Datamodel.Extensions;
using Ares.Device;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;

namespace Ares.Core.Device.Remote;

public sealed class RemoteDevice : AresDevice, IAsyncDisposable
{
  private readonly GrpcChannel _channel;
  private DeviceCommandDescriptor[] _commands = [];
  private readonly BehaviorSubject<AresStruct> _stateSubject = new(new AresStruct());
  private CancellationTokenSource _stateStreamCts = new();
  private readonly ILogger<RemoteDevice> _logger;
  private readonly INotificationHandler _notificationHandler;
  private Metadata? _latestMetadata = null;
  private readonly IDatamodelVersionValidator _datamodelVersionValidator;
  private DevicePollingSettings _pollingSettings = new()
  {
    IntervalMs = 1000,
    PollingType = PollingType.Interval
  };

  public RemoteDevice(RemoteConnectionInfo remoteInfo, ILogger<RemoteDevice> logger, INotificationHandler notificationHandler, IDatamodelVersionValidator datamodelVersionValidator) : base(remoteInfo.ConnectionInfo)
  {
    _channel = GrpcChannel.ForAddress(remoteInfo.Address);
    UniqueId = remoteInfo.ConnectionInfo.DeviceId;
    Address = new Uri(remoteInfo.Address);
    _logger = logger;
    _datamodelVersionValidator = datamodelVersionValidator;
    _notificationHandler = notificationHandler;
  }

  public Uri Address { get; }

  public ConcurrentDictionary<string, AresValue> Settings { get; } = new();

  // sets the polling options with the option to restart/start the stream
  public void SetPollingSettings(DevicePollingSettings pollingSettings, bool restartStream = false)
  {
    _pollingSettings = pollingSettings;

    if(restartStream)
    {
      _ = StartStateStream();
    }
  }

  public override async Task<List<DeviceCommandDescriptor>> GetCommandDescriptorsAsync()
  {
    return await BuildCommandDescriptorsAsync();
  }

  public override async Task<bool> Activate(CancellationToken ct)
  {
    await FetchOperationalStatus();
    if(Status.OperationalState != OperationalState.Active)
    {
      await _notificationHandler.HandleNotification($"Failed to Activate Device: {Name}", "ARES tried to activate this device but failed, likely due to a connection issue", NotificationSeverityEnum.Error);
      return false;
    }
    await VerifyDatamodelCompatability();
    await FetchInfo();
    await FetchCommands();
    await FetchSettings();
    await FetchStateSchema();
    _ = StartStateStream();
    return true;
  }

  public async Task StopStateStream()
  {
    await _stateStreamCts.CancelAsync();
    _stateStreamCts = new CancellationTokenSource();
  }

  public async Task StartStateStream()
  {
    var token = _stateStreamCts.Token;
    var client = GetClient();
    try
    {
      using var call = client.GetStateStream(new DeviceStateStreamRequest { PollingSettings = _pollingSettings }, cancellationToken: token);
      await foreach(var state in call.ResponseStream.ReadAllAsync(token))
      {
        if(!state.DeviceStateData.Any())
          #pragma warning disable CS0612 // We know this is obsolete, but this is required for backwards compatability for now
          _stateSubject.OnNext(state.State);
          #pragma warning restore CS0612 // We know this is obsolete, but this is required for backwards compatability for now

        else
        {
          var stitchedStateData = new AresStruct();

          foreach(var item in state.DeviceStateData)
          {
            stitchedStateData.AddValue(item.Name, item.Value);

            if(DisplaySettings.TryGetValue(item.Name, out var value))
            {
              value.DisplayOnUI = item.DisplayInUi;
              value.Index = item.Index;
            }

            else
              DisplaySettings[item.Name] = new StateDisplayInfo { Index = item.Index, DisplayOnUI = item.DisplayInUi };
          }

          _stateSubject.OnNext(stitchedStateData);
        }
      }
    }
    catch(RpcException e) when(e.StatusCode == StatusCode.Cancelled)
    {
      Console.WriteLine($"Exception In State Stream for Remote Device {Name}: {e.Message}");
      _logger.LogError("Exception In State Stream for Remote Device {name}: {message}", Name, e.Message);
    }
    catch(RpcException e)
    {
      Status = new DeviceOperationalStatus
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"State stream disconnected: {e.Message}" 
      };

      Console.WriteLine($"Exception In State Stream for Remote Device {Name}: {e.Message}");
      _logger.LogError("Exception In State Stream for Remote Device {name}: {message}", Name, e.Message);
    }
    catch(Exception e)
    {
      Status = new DeviceOperationalStatus
      { 
        OperationalState = OperationalState.Error, 
        Message = $"Unspecified error occurred while fetching device state: {e.Message}" 
      };

      Console.WriteLine($"Exception In State Stream for Remote Device {Name}: {e.Message}");
      _logger.LogError("Exception In State Stream for Remote Device {name}: {message}", Name, e.Message);
    }
  }

  public override Task<AresStruct> GetState()
  {
    return Task.FromResult(_stateSubject.Value ?? new AresStruct()); 
  }

  internal async Task FetchOperationalStatus()
  {
    try
    {
      var callOpts = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(5));
      var client = GetClient();
      var call = client.GetOperationalStatusAsync(new Empty(), callOpts);
      _latestMetadata = await call.ResponseHeadersAsync;
      var status = await call.ResponseAsync;
      Status = status;
    }
    catch(RpcException e)
    {
      Status = new DeviceOperationalStatus 
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"Unable to connect to remote device: {e.Message}" 
      };

      _logger.LogWarning("Unable to connect to remote device {device_name}: {error}", Name, e.Message);
    }
  }

  internal async Task VerifyDatamodelCompatability()
  {
    if(_latestMetadata is null)
      return;

    await _datamodelVersionValidator.CheckDatamodelVersionValidity(_latestMetadata, Name);
  }

  internal async Task FetchCommands()
  {
    try
    {
      await BuildCommandDescriptorsAsync();
    }
    catch(RpcException ex)
    {
      Status = new DeviceOperationalStatus 
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"Failed to fetch commands. Possible connection issue." 
      };

      _logger.LogWarning("Unable to fetch commands. Possible connection issues with remote device {device_name}: {error}", Name, ex.Message);
    }
  }

  internal async Task FetchStateSchema()
  {
    var client = GetClient();
    try
    {
      var response = await client.GetStateSchemaAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));
      StateSchema = response.Schema;
    }
    catch(RpcException ex)
    {
      Status = new DeviceOperationalStatus 
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"Failed to fetch state schema. Possible connection issue." 
      };

      _logger.LogWarning("Failed to fetch state schema. Possible connection issues with remote device {device_name}: {error}", Name, ex.Message);
    }
  }

  internal async Task FetchInfo()
  {
    var client = GetClient();
    try
    {
      var callOpts = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(5));
      var info = await client.GetInfoAsync(new Empty(), callOpts);
      Type = info.Name;
      Version = info.Version;
      Description = info.Description;
    }
    catch(RpcException ex)
    {
      Status = new DeviceOperationalStatus 
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"Failed to fetch info. Possible connection issue." 
      };

      _logger.LogWarning("Failed to fetch device info. Possible connection issues with remote device {device_name}: {exception}", Name, ex.Message);
    }
  }

  public override async Task EnterSafeMode(CancellationToken ct)
  {
    // Errors are left to the caller, which has to report that this device may not be safe
    var client = GetClient();
    _logger.LogCritical("Remote Device {device_name} is entering safe mode!", Name);

    // Shorter than the timeout in SafeModeExtensions, so that the request itself ends before ARES stops waiting for it
    await client.EnterSafeModeAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);
  }

  public async override Task<CommandResult> ExecuteCommand(string command, List<DeviceCommandArgument> arguments, CancellationToken token)
  {
    var client = GetClient();
    var executionRequest = new ExecuteCommandRequest { CommandName = command, Arguments = new AresStruct() };
    foreach(var argument in arguments)
    {
      executionRequest.Arguments.Fields[argument.ArgName] = argument.ArgValue;
    }

    var executionResult = await client.ExecuteCommandAsync(executionRequest, cancellationToken: token);

    var cmdResult = new CommandResult
    {
      Success = executionResult.Success,
      Result = executionResult.Result,
      Error = executionResult.Error
    };

    return cmdResult;
  }

  internal async Task FetchSettings()
  {
    var client = GetClient();
    try
    {;
      var response = await client.GetSettingsSchemaAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));

      if(response.Schema is not null)
        SettingSchema = response.Schema;
    }
    catch(RpcException ex)
    {
      Status = new DeviceOperationalStatus 
      { 
        OperationalState = OperationalState.Inactive, 
        Message = $"Failed to fetch settings. Possible connection issue." 
      };

      _logger.LogError("Caught an RPC Exception Fetching Operational Status for {Name}: {ex.Message}", Name, ex.Message);
    }

    try
    {
      var response = await client.GetCurrentSettingsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));

      if(response.Settings is not null)
        await UpdateSettings(response.Settings);
    }
    catch(RpcException ex)
    {
      _logger.LogWarning("Failed to fetch current settings for remote device {device_name}: {error}", Name, ex.Message);
    }

    var newSettings = SettingSchema.Fields.Where(entry => !Settings.ContainsKey(entry.Key)).ToArray();
    var removedSettings = Settings.Where(entry => !SettingSchema.Fields.ContainsKey(entry.Key)).ToArray();

    foreach(var removedSetting in removedSettings)
      Settings.Remove(removedSetting.Key, out _);

    foreach(var newSetting in newSettings)
    {
      if(newSetting.Value.DefaultValue is not null)
      {
        Settings[newSetting.Key] = newSetting.Value.DefaultValue;
      }

      else if(newSetting.Value.Type == AresDataType.String)
        Settings[newSetting.Key] = AresValueHelper.CreateDefault(newSetting.Value.Type, newSetting.Value.StringChoices?.Strings);

      else if(newSetting.Value.Type == AresDataType.Number)
      {
        Settings[newSetting.Key] = AresValueHelper.CreateDefault(
          newSetting.Value.Type,
          newSetting.Value.NumberChoices?.Numbers);
      }

      else
      {
        Settings[newSetting.Key] = AresValueHelper.CreateDefault(newSetting.Value.Type);
      }
    }
  }

  internal async Task UpdateInfo(DeviceInfo info)
  {
    Type = info.Type;
    Description = info.Description;
    Version = info.Version;
    SettingSchema = info.SettingsSchema;
    _commands = [.. info.Commands];
    await FetchSettings();
  }

  public async override Task UpdateSettings(AresStruct settings)
  {
    foreach(var setting in Settings)
    {
      var newValue = settings.Fields.GetValueOrDefault(setting.Key);
      if(newValue is null)
        continue;

      Settings[setting.Key] = newValue;
    }

    var aresSettings = new AresStruct();
    aresSettings.Fields.Add(Settings);

    var client = GetClient();
    await client.SetSettingsAsync(new SetSettingsRequest { Settings = aresSettings }, deadline: DateTime.UtcNow.AddSeconds(5));    
  }

  private AresRemoteDeviceService.AresRemoteDeviceServiceClient GetClient()
  {
    return new AresRemoteDeviceService.AresRemoteDeviceServiceClient(_channel);
  }

  public async ValueTask DisposeAsync()
  {
    await _stateStreamCts.CancelAsync();
    _stateStreamCts.Dispose();
    _stateSubject.OnCompleted();
    _stateSubject.Dispose();
    await _channel.ShutdownAsync();
    _channel.Dispose();
  }

  public override async Task<AresStruct> GetSettings()
  {
    var client = GetClient();
    var response = await client.GetCurrentSettingsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));
    return response.Settings;
  }

  protected override async Task<List<DeviceCommandDescriptor>> BuildCommandDescriptorsAsync()
  {
    var client = GetClient();
    try
    {
      var callOpts = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(5));
      var cmdResponse = await client.GetCommandsAsync(new Empty(), callOpts);
      _commands = [.. cmdResponse.Commands];
      return _commands.ToList();
    }
    catch(RpcException ex)
    {
      Status = new DeviceOperationalStatus
      {
        OperationalState = OperationalState.Inactive,
        Message = $"Failed to fetch commands. Possible connection issue."
      };

      _logger.LogWarning("Failed to fetch commands for remote device {device_name}: {error}", Name, ex.Message);
      return [];
    }
  }

  public override IObservable<AresStruct> StateStream => _stateSubject.AsObservable();
  public AresStruct? CurrentState => _stateSubject.Value;
  public ConcurrentDictionary<string, StateDisplayInfo> DisplaySettings { get; set; } = [];
}
using Ares.Core.Device.Managers;
using Ares.Core.Device.Plugins.Drivers;
using Ares.Core.Device.Providers;
using Ares.Core.Grpc.Services;
using Ares.Datamodel.Device;
using Ares.Device;
using Ares.Services;
using Ares.Services.Device;
using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System.Collections.ObjectModel;
using UI.Application.Notifications;

namespace UI.Features.Devices.Plugin;

public partial class PluginDeviceSettingsListViewModel : ReactiveObject, IAsyncDisposable
{
  private readonly DevicesService _devicesService;
  private readonly IDeviceConfigProvider _configProvider;
  private readonly IAresDeviceProvider _deviceProvider;
  private readonly IAresUINotificationService _notificationService;
  private readonly IDeviceConfigManager _deviceConfigManager;
  private IDisposable? _deviceProviderSubscription;
  private readonly SemaphoreSlim _refreshLock = new(1, 1);
  private int _disposed;


  public PluginDeviceSettingsListViewModel(DevicesService devicesClient,
    IAresUINotificationService notificationService, 
    IAresDeviceProvider deviceProvider, 
    IDeviceConfigProvider configProvider,
    IDeviceConfigManager deviceConfigManager)
  {
    _devicesService = devicesClient;
    _notificationService = notificationService;
    _configProvider = configProvider;
    _deviceProvider = deviceProvider;
    _deviceConfigManager = deviceConfigManager;
  }

  public async Task Initialize(DeviceDriver driver)
  {
    DeviceClassName = driver.Manifest.DeviceTypeName;
    Driver = driver;
    _deviceProviderSubscription = _deviceProvider.Connect().OnItemRemoved(DevicesUpdated).OnItemAdded(DevicesUpdated).Subscribe();
    await UpdateAvailableDevices();
  }

  private void DevicesUpdated(IAresDevice newDevice, string reason)
  {
    _ = UpdateAvailableDevices();
  }

  private async Task UpdateAvailableDevices()
  {
    if(Volatile.Read(ref _disposed) != 0)
      return;

    await _refreshLock.WaitAsync();
    try
    {
      if(Volatile.Read(ref _disposed) != 0)
        return;

      IsLoading = true;
      try
      {
        var request = new DeviceConfigRequest { DeviceType = DeviceClassName };
        var response = _configProvider.GetAllConfigs().Where(c => c.DriverId == Driver.UniqueId).ToList();
        UpdateViewModels(response);
      }
      catch (Exception e)
      {
        _notificationService.PushNotification(new AresNotification
        {
            Message = $"Could not retrieve devices for {DeviceClassName}. {e.Message}",
            Title = "Connection Error",
            NotificationSeverity = Severity.Error
        });
        SettingsViewModels.Clear();
      }
      finally
      {
        IsLoading = false;
      }
    }
    finally
    {
      _refreshLock.Release();
    }
  }

  private void UpdateViewModels(IEnumerable<DeviceConfig> deviceConfigs)
  {
    SettingsViewModels.Clear();
    var viewModels = deviceConfigs.Select(device => new PluginDeviceSettingsViewModel(device, Driver, _devicesService, _deviceProvider, _notificationService, _deviceConfigManager, OnDeviceRemoved)).ToList();
    viewModels.ForEach(SettingsViewModels.Add);
  }

  public async Task AddNewPluginDevice(DeviceConfig config)
  {
    try
    {
      var request = new AddDeviceRequest { DeviceConfig = config, DeviceName = config.DeviceName };
      var response = await _devicesService.AddAresDevice(request, null);

      if(response.Success)
      {
        PushNotification(new AresNotification() 
        {
          Title = $"Added new device {config.DeviceName}",
          NotificationSeverity = Severity.Success,
          Message = $"Successfully Added {config.DeviceName}" 
        });
        await UpdateAvailableDevices();
      }

      else
      {
        PushNotification(new AresNotification() 
        {
          Message = $"Failed to add device {config.DeviceName}. {response.ErrorMessage}",
          NotificationSeverity = Severity.Error,
          Title = "Error Trying to Add Device" 
        });
      }
    }

    catch (Exception e)
    {
      PushNotification(new AresNotification() 
      { 
        Message = $"Failed to add device {config.DeviceName}. {e.Message}", 
        Title = "Error Adding Device", 
        NotificationSeverity = Severity.Error 
      });
    }
  }

  private async Task OnDeviceRemoved() 
    => await UpdateAvailableDevices();

  public PluginDeviceConfigEditViewModel GetNewConfigEditViewModel() 
    => new(new DeviceConfig(), Driver, true, _devicesService);
  
  public void PushNotification(AresNotification notification) 
    => _notificationService.PushNotification(notification);

  public ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
      return ValueTask.CompletedTask;

    _deviceProviderSubscription?.Dispose();
    return ValueTask.CompletedTask;
  }

  [Reactive]
  public partial string DeviceClassName { get; set; } = string.Empty;

  public ObservableCollection<PluginDeviceSettingsViewModel> SettingsViewModels { get; } = [];

  [Reactive]
  public partial bool IsLoading { get; private set; }

  public DeviceDriver Driver { get; set; } = new DeviceDriver(string.Empty);
}
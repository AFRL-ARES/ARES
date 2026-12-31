using Ares.Core.Device.Plugins.Drivers;
using Ares.Core.Device.Providers;
using Ares.Core.Device.Repos;
using Ares.Core.Notifications;
using Ares.Datamodel.Device;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ares.Core.Device.Managers;

public class DeviceConfigManager : IDeviceConfigManager
{
  private readonly IDbContextFactory<CoreDatabaseContext> _dbContextFactory;
  private readonly IDriverDatabaseManager _driverDbManager;
  private readonly IDeviceDriverProvider _driverProvider;
  private readonly ILogger<DeviceConfigManager> _logger;
  private readonly INotificationHandler _notificationHandler;
  private IDeviceConfigRepo _configRepo;

  public DeviceConfigManager(IDbContextFactory<CoreDatabaseContext> dbContextFactory, 
    IDriverDatabaseManager driverDbManager, 
    IDeviceDriverProvider driverProvider, 
    IDeviceConfigRepo configRepo,
    ILogger<DeviceConfigManager> logger,
    INotificationHandler notificationHandler)
  {
    _dbContextFactory = dbContextFactory;
    _configRepo = configRepo;
    _driverDbManager = driverDbManager;
    _driverProvider = driverProvider;
    _notificationHandler = notificationHandler;
    _logger = logger;
  }

  public async Task LoadConfigs()
  {
    await using var context = _dbContextFactory.CreateDbContext();
    await HandleMissingDriver(context);
    await HandleMissingProtocols(context);
    var existingDeviceConfigs = await context.DeviceConfigs.ToListAsync();
    existingDeviceConfigs.ForEach(_configRepo.AddOrUpdate);
  }

  public async Task Add(DeviceConfig config)
  {
    if(_configRepo.Any(existingConfig => existingConfig.DeviceName == config.DeviceName))
      throw new InvalidOperationException($"A device with the name {config.DeviceName} already exists, ARES requires all device names to be unique!");

    if(config.SerialInfo is not null)
    {
      //Check for other devices using this serial port. If there are any, they should use a matching driver
      var otherDevicesUsingSerialPorts = _configRepo.Where(c => c.SerialInfo is not null && c.SerialInfo.PortName == config.SerialInfo.PortName && c.DriverId != config.DriverId);

      if(otherDevicesUsingSerialPorts.Any())
      {
        var device = otherDevicesUsingSerialPorts.First();
        throw new InvalidOperationException($"Tried to create a new device, but the serial port {config.SerialInfo.PortName} is already in use by another device, " +
          $"specifically {device.DeviceName}. " +
          $"Only devices that share a protocol can share a serial resource. Your new device uses the protocol {config.SerialInfo.Protocol}, " +
          $"but the existing device uses the protocol {device.SerialInfo.Protocol}");
      }

      //Ensure No Serial ID Conflicts First
      if(config.SerialInfo.HasSerialId)
      {
        var matchingDeviceTypes = _configRepo.Where(c => c.DriverId == config.DriverId);
        if(matchingDeviceTypes.Any(c => c.SerialInfo.SerialId == config.SerialInfo.SerialId && c.SerialInfo.PortName == config.SerialInfo.PortName))
          throw new InvalidOperationException("Tried to create a new device, but the device was requested with a Serial ID already assigned to another device of the same type.");
      }
    }

    config.UniqueId = Guid.NewGuid().ToString();
    config.DeviceId = Guid.NewGuid().ToString();

    await using var context = _dbContextFactory.CreateDbContext();
    var existingDeviceConfig = await context.DeviceConfigs.FirstOrDefaultAsync(existingConfig => existingConfig.UniqueId == config.UniqueId);
    if(existingDeviceConfig is not null)
      throw new InvalidOperationException($"A device with id {config.UniqueId} already exists in the configuration database");

    context.DeviceConfigs.Add(config);
    await context.SaveChangesAsync();
    _configRepo.AddOrUpdate(config);
  }

  public async Task Remove(string id)
  {
    await using var context = _dbContextFactory.CreateDbContext();
    var genericConfig = await context.DeviceConfigs.FirstOrDefaultAsync(config => config.UniqueId == id);
    if(genericConfig is null)
      return;

    context.DeviceConfigs.Remove(genericConfig);
    await context.SaveChangesAsync();
    _configRepo.Remove(id);
  }

  public async Task Update(string id, DeviceConfig config)
  {
    await using var context = _dbContextFactory.CreateDbContext();
    var existingConfig = await context.DeviceConfigs.FirstOrDefaultAsync(c => c.UniqueId == id);
    if(existingConfig is null)
      return;

    existingConfig.DeviceName = config.DeviceName;
    existingConfig.SerialInfo = config.SerialInfo;
    existingConfig.DeviceSettings = config.DeviceSettings;
    existingConfig.DriverId = config.DriverId;
    existingConfig.IsSimulated = config.IsSimulated;
    existingConfig.DeviceSettings = config.DeviceSettings;

    await context.SaveChangesAsync();
    _configRepo.AddOrUpdate(existingConfig);
  }

  private async Task HandleMissingDriver(CoreDatabaseContext context)
  {
    var configs = await context.DeviceConfigs.ToListAsync();
    var archivedDrivers = await _driverDbManager.GetAllDrivers();
    var currentDrivers = _driverProvider.GetAllDeviceDrivers();

    var currentDriverIds = currentDrivers.Select(d => d.UniqueId).ToHashSet();
    var archivedDriverMap = archivedDrivers.ToDictionary(d => d.DriverId);
    bool hasUpdates = false;

    foreach(var config in configs)
    {
      if(config.DriverId is null)
      {
        _logger.LogWarning("ARES detected a device with a null driver ID. If you recently migrated to a new database this may be normal. {DeviceName}", config.DeviceName);
        context.DeviceConfigs.Remove(config);
        continue;
      }

      if(currentDriverIds.Contains(config.DriverId))
        continue;

      if(archivedDriverMap.TryGetValue(config.DriverId, out var archivedDriver))
      {
        _logger.LogInformation("ARES detected a missing driver for the device {DeviceName}. Failed to find a matching driver the the Driver ID of {driver_id}", config.DeviceName, config.DriverId);
        var currentMatch = currentDrivers.FirstOrDefault(cd => cd.Manifest.DeviceTypeName == archivedDriver.DisplayName);

        if(currentMatch is not null)
        {
          _logger.LogInformation("ARES found a replacement driver for the device {DeviceName} and will update that device to use this new driver. New driver ID: {DriverID}", config.DeviceName, config.DriverId);
          config.DriverId = currentMatch.UniqueId;
          hasUpdates = true;
          continue;
        }

        var noNewDriverMessage = $"ARES detected the driver for '{config.DeviceName}' was deleted. An archived driver was found, but a replacement could not be located. " +
                                 "To avoid the presence of ghost devices, ARES has deleted this device from your system.";

        _logger.LogWarning(noNewDriverMessage);
        await _notificationHandler.HandleNotification("Device Automatically Deleted", noNewDriverMessage, NotificationSeverityEnum.Warning);
        context.DeviceConfigs.Remove(config);
        continue;
      }

      var message = $"ARES detected the driver for '{config.DeviceName}' was deleted, and no reference of this device's driver was found in the driver archive. " +
                    "To avoid the presence of ghost devices, ARES has deleted this device from your system.";

      _logger.LogWarning(message);
      await _notificationHandler.HandleNotification("Device Automatically Deleted", message, NotificationSeverityEnum.Warning);
      await Remove(config.UniqueId);
    }

    if(hasUpdates)
      await context.SaveChangesAsync();
  }

  private async Task HandleMissingProtocols(CoreDatabaseContext context)
  {
    var configs = await context.DeviceConfigs.ToListAsync();
    var currentDrivers = _driverProvider.GetAllDeviceDrivers();
    var hasUpdates = false;

    foreach(var config in configs)
    {
      var matchingDriver = currentDrivers.FirstOrDefault(d => d.UniqueId == config.DriverId);

      if(matchingDriver is null)
        continue;

      if(config.SerialInfo is not null)
      {
        config.SerialInfo.Protocol = matchingDriver?.Manifest?.SerialSettings?.DefaultProtocol ?? "";
        hasUpdates = true;
      }
    }

    if(hasUpdates)
      await context.SaveChangesAsync();
  }
}

using Ares.Core.Device.Repos;
using Ares.Core.Device.State.Logging;
using Ares.Datamodel;
using Ares.Datamodel.Device;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Net;
using Tecan.Sila2;
using Tecan.Sila2.Client;

namespace Ares.Core.Device.Sila;

public class SilaDeviceManager : ISilaDeviceManager
{
  private readonly IDbContextFactory<CoreDatabaseContext> _dbContextFactory;
  private readonly SilaClient _silaClient;
  private readonly IAresDeviceRepo _deviceRepo;
  private readonly List<SilaDeviceMonitor> _monitors;
  private readonly ILoggerFactory _loggerFactory;
  private readonly StateLoggerManager _stateLoggerManager;
  private readonly ILogger<SilaDeviceManager> _logger;

  public SilaDeviceManager(SilaClient client, 
    IAresDeviceRepo deviceRepo, 
    IDbContextFactory<CoreDatabaseContext> dbContextFactory,
    ILoggerFactory loggerFactory,
    StateLoggerManager stateLoggerManager,
    ILogger<SilaDeviceManager> logger)
  {
    _silaClient = client;
    _deviceRepo = deviceRepo;
    _dbContextFactory = dbContextFactory;
    _loggerFactory = loggerFactory;
    _monitors = new List<SilaDeviceMonitor>();
    _stateLoggerManager = stateLoggerManager;
    _logger = logger;
  }

  public async Task<bool> RemoveDevice(string deviceId)
  {
    var matchingDevice = _deviceRepo.FirstOrDefault(d => d.UniqueId == deviceId);
    if(matchingDevice is null || matchingDevice is not SilaDevice)
      return false;

    _deviceRepo.Remove(deviceId);
    using var ctx = _dbContextFactory.CreateDbContext();
    var matchingConfig = ctx.SilaConfigs.FirstOrDefault(d => d.UniqueId.Equals(deviceId));

    if(matchingConfig is not null)
    {
      ctx.Remove(matchingConfig);
      await ctx.SaveChangesAsync();
    }

    var monitor = _monitors.First(m => m.DeviceId == deviceId);
    monitor.Dispose();
    _monitors.Remove(monitor);

    await _stateLoggerManager.RemoveLogger(deviceId, removeSettings: true);

    return true;
  }

  public async Task<SilaDevice?> Create(ServerData data)
  {
    var deviceId = data.Config.Uuid.ToString();
    if(_deviceRepo.FirstOrDefault(device => device.UniqueId == deviceId) is SilaDevice registered)
      return registered;

    var newConfig = new SilaDeviceConfig()
    {
      UniqueId = deviceId,
      ServerName = data.Config.Name,
      Description = data.Info.Description,
      Type = data.Info.Type,
      VendorUri = data.Info.VendorUri,
      Version = data.Info.Version,
      Address = data.Address ?? "Unknown"
    };

    var newSilaDevice = ConfigToDevice(newConfig, data);
    try
    {
      await newSilaDevice.Activate(CancellationToken.None);

      await using var context = await _dbContextFactory.CreateDbContextAsync();
      await context.SilaConfigs.AddAsync(newConfig);
      await context.SaveChangesAsync();
    }
    catch
    {
      await newSilaDevice.DisposeAsync();
      throw;
    }

    _deviceRepo.AddOrUpdate(newSilaDevice);
    var monitor = new SilaDeviceMonitor(newSilaDevice, _loggerFactory.CreateLogger<SilaDeviceMonitor>());
    _monitors.Add(monitor);

    return newSilaDevice;
  }

  public async Task<SilaDevice?> Create(string address, int port)
  {
    var server = await _silaClient.TryConnectToServer(address, port);

    if(server is null)
      return null;

    var device = await Create(server);
    return device;
  }

  public Task<IEnumerable<ServerData>> UpdateAvailableSilaDevices()
    => Task.Run(_silaClient.DiscoverServers);
  
  private SilaDevice ConfigToDevice(SilaDeviceConfig config, ServerData data)
  {
    var deviceInfo = new DeviceConnectionInfo()
    {
      DeviceId = config.UniqueId,
      DeviceName = config.ServerName,
      DeviceSettings = new AresStruct(),
      Simulated = false
    };

    var silaDevice = new SilaDevice(data, deviceInfo, _silaClient, _loggerFactory.CreateLogger<SilaDevice>());
    return silaDevice;
  }

  public async Task LoadSilaDevices()
  {
    using var ctx = _dbContextFactory.CreateDbContext();
    var configs = await ctx.SilaConfigs.ToArrayAsync();
    var devices = await Task.WhenAll(configs.Select(LoadExistingSilaDevice));
    var nonNullDevices = devices.OfType<SilaDevice>().ToArray();
    foreach(var device in nonNullDevices)
    {
      _deviceRepo.AddOrUpdate(device);
      var monitor = new SilaDeviceMonitor(device, _loggerFactory.CreateLogger<SilaDeviceMonitor>());
      _monitors.Add(monitor);

      await _stateLoggerManager.SetupLogger(device);
    }

    _logger.LogInformation("Finished Loading the SiLA Devices");
  }

  public async Task<SilaDevice?> LoadExistingSilaDevice(SilaDeviceConfig deviceConfig)
  {
    var parsed = IPEndPoint.TryParse(deviceConfig.Address, out var endPoint);

    if(!parsed || endPoint is null)
      return null;

    ServerData? serverData;

    serverData = await _silaClient.TryConnectToServer(endPoint.Address.ToString(), endPoint.Port);

    if(serverData is null)
    {
      serverData = CreateOfflineSilaDevice(deviceConfig);
      var offlineDevice = ConfigToDevice(deviceConfig, serverData);
      return offlineDevice;
    }

    var device = ConfigToDevice(deviceConfig, serverData);
    await device.Activate(CancellationToken.None);
    return device;
  }

  public ServerData CreateOfflineSilaDevice(SilaDeviceConfig deviceConfig)
  {
    var serverConfig = new ServerConfig(deviceConfig.ServerName, Guid.Parse(deviceConfig.UniqueId));
    var serverInformation = new ServerInformation(deviceConfig.Type, deviceConfig.Description, deviceConfig.VendorUri, deviceConfig.Version);

    var newData = new ServerData(serverConfig, serverInformation, [], null, null, deviceConfig.Address);
    return newData;
  }
}
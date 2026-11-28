using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ares.Core.Device.Providers;
using Ares.Core.Device.Sila;
using Ares.Datamodel.Device;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Tecan.Sila2;

namespace Ares.Core.Grpc.Services;

public sealed class SilaDevicesService(
  ISilaDeviceManager manager,
  IAresDeviceProvider devices,
  IDbContextFactory<CoreDatabaseContext> contexts) : AresSilaDevices.AresSilaDevicesBase, IDisposable
{
  private readonly SemaphoreSlim _registration = new(1);

  public override async Task<SilaDeviceList> List(Empty request, ServerCallContext context)
  {
    await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
    var saved = await db.SilaConfigs.AsNoTracking().OrderBy(config => config.ServerName).ToArrayAsync(context.CancellationToken);
    return new SilaDeviceList { Devices = { saved } };
  }

  public override async Task<SilaDeviceList> Discover(Empty request, ServerCallContext context)
  {
    RequireLiveMode();
    var discovered = await manager.UpdateAvailableSilaDevices().WaitAsync(context.CancellationToken);
    return new SilaDeviceList { Devices = { discovered.Select(ToConfig) } };
  }

  public override async Task<ResourceId> Register(RegisterSilaDeviceRequest request, ServerCallContext context)
  {
    RequireLiveMode();
    await _registration.WaitAsync(context.CancellationToken);
    try
    {
      SilaDevice? registered;
      switch(request.SourceCase)
      {
        case RegisterSilaDeviceRequest.SourceOneofCase.DiscoveredId:
          var discovered = await manager.UpdateAvailableSilaDevices().WaitAsync(context.CancellationToken);
          var server = discovered.FirstOrDefault(item => item.Config.Uuid.ToString() == request.DiscoveredId);
          if(server is null)
            throw new RpcException(new Status(StatusCode.NotFound, "SiLA device could not be discovered."));
          registered = devices.GetDevice<SilaDevice>(request.DiscoveredId) ?? await manager.Create(server);
          break;
        case RegisterSilaDeviceRequest.SourceOneofCase.Endpoint:
          if(string.IsNullOrWhiteSpace(request.Endpoint.Address) || request.Endpoint.Port is < 1 or > 65535)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "A valid SiLA address and port are required."));
          registered = await manager.Create(request.Endpoint.Address, request.Endpoint.Port);
          break;
        case RegisterSilaDeviceRequest.SourceOneofCase.None:
        default:
          throw new RpcException(new Status(StatusCode.InvalidArgument, "Select a discovered device or enter its endpoint."));
      }
      if(registered is null)
        throw new RpcException(new Status(StatusCode.Unavailable, "The SiLA device could not be reached."));
      return new ResourceId { Id = registered.UniqueId };
    }
    finally
    {
      _registration.Release();
    }
  }

  public override async Task<Empty> Remove(ResourceId request, ServerCallContext context)
  {
    RequireLiveMode();
    await _registration.WaitAsync(context.CancellationToken);
    try
    {
      if(!await manager.RemoveDevice(request.Id))
        throw new RpcException(new Status(StatusCode.NotFound, "SiLA device not found."));
      return new Empty();
    }
    finally
    {
      _registration.Release();
    }
  }

  public void Dispose() => _registration.Dispose();

  private static void RequireLiveMode()
  {
    if(AresConfig.DemoMode)
      throw new RpcException(new Status(StatusCode.FailedPrecondition, "SiLA hardware access is disabled in demo mode."));
  }

  private static SilaDeviceConfig ToConfig(ServerData server)
    => new()
    {
      UniqueId = server.Config.Uuid.ToString(),
      ServerName = server.Config.Name,
      Description = server.Info.Description,
      Type = server.Info.Type,
      VendorUri = server.Info.VendorUri,
      Version = server.Info.Version,
      Address = server.Address ?? ""
    };
}

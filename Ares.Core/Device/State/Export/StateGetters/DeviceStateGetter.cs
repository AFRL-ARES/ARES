using Ares.Core.Device.Repos;
using Ares.Core.Device.State.Logging;
using Ares.Datamodel.Device;
using Microsoft.EntityFrameworkCore;

namespace Ares.Core.Device.State.Export.StateGetters;

public class DeviceStateGetter : IDeviceStateGetter
{
  private readonly IDbContextFactory<CoreDatabaseContext> _dbContextFactory;
  private readonly IAresDeviceRepo _deviceRepo;

  public DeviceStateGetter(IAresDeviceRepo deviceRepo, IDbContextFactory<CoreDatabaseContext> dbContextFactory)
  {
    _dbContextFactory = dbContextFactory;
    _deviceRepo = deviceRepo;
  }

  public async Task<IDictionary<string, TState[]>> GetStates<TState>(DeviceStateRequestFilter request, CancellationToken token) where TState : class, IDeviceState
  {
    await using var context = await _dbContextFactory.CreateDbContextAsync(token);
    var stateQuery = await DeviceStateQueryBuilder.BuildQuery<TState>(request, context);
    var stateGroups = await stateQuery.GroupBy(state => state.DeviceId).ToArrayAsync(token);
    var namesById = _deviceRepo.GetAll().ToDictionary(device => device.UniqueId, device => device.Name);
    var stateMap = new Dictionary<string, TState[]>();

    foreach(var group in stateGroups)
    {
      token.ThrowIfCancellationRequested();
      var id = group.Key ?? "";
      var name = namesById.TryGetValue(id, out var registeredName) && !string.IsNullOrWhiteSpace(registeredName)
        ? registeredName : string.IsNullOrEmpty(id) ? "Unknown device" : id;
      var states = group.ToArray();
      if(stateMap.TryAdd(name, states))
        continue;

      var disambiguatedName = $"{name} ({id})";
      for(var suffix = 2; !stateMap.TryAdd(disambiguatedName, states); suffix++)
        disambiguatedName = $"{name} ({id}, {suffix})";
    }
    return stateMap;
  }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Ares.Core.Device.Providers;
using Ares.Datamodel;
using DynamicData;

namespace Ares.Core.Grpc.Services;

public sealed class DeviceStateSnapshots : IDisposable
{
  private readonly ConcurrentDictionary<string, AresStruct> _states = new();
  private readonly Dictionary<string, IDisposable> _subscriptions = new();
  private readonly IDisposable _devices;
  private readonly object _gate = new();

  public DeviceStateSnapshots(IAresDeviceProvider devices)
  {
    _devices = devices.Connect().Subscribe(changes =>
    {
      lock(_gate)
      {
        foreach(var change in changes)
        {
          if(change.Reason is not (ChangeReason.Add or ChangeReason.Update or ChangeReason.Remove))
            continue;
          if(_subscriptions.Remove(change.Key, out var subscription))
            subscription.Dispose();
          _states.TryRemove(change.Key, out _);

          if(change.Reason is ChangeReason.Add or ChangeReason.Update)
          {
            _subscriptions[change.Key] = change.Current.StateStream.Subscribe(
              state =>
              {
                if(state is not null)
                  _states[change.Key] = state.Clone();
              },
              error => _states.TryRemove(change.Key, out _));
          }
        }
      }
    });
  }

  public AresStruct? Get(string deviceId)
    => _states.TryGetValue(deviceId, out var state) ? state.Clone() : null;

  public void Dispose()
  {
    _devices.Dispose();
    lock(_gate)
    {
      foreach(var subscription in _subscriptions.Values)
        subscription.Dispose();
      _subscriptions.Clear();
      _states.Clear();
    }
  }
}

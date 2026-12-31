using System;
using System.Threading;
using Ares.Services;

namespace Ares.Core.Grpc;

public class StartupStateTracker
{
  private int _ready;
  public bool IsReady => Volatile.Read(ref _ready) == 1;

  public event Action? OnSystemReady;

  public void MarkAsReady()
  {
    if(Interlocked.Exchange(ref _ready, 1) != 0)
      return;
    ServerStatusHelper.ServerStatusSubject.OnNext(new ServerStatusResponse
    {
      ServerStatus = ServerStatus.Idle,
      StatusMessage = "ARES startup completed."
    });
    OnSystemReady?.Invoke();
  }
}

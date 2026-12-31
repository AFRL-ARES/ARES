using System.Reactive.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Ares.Core.Grpc.Services;

public class AresServerInfoService(StartupStateTracker startup) : AresServerInfo.AresServerInfoBase
{
  public const string StatusAccessPolicy = "AresServerStatus";

  public override Task<ServerInfoResponse> GetServerInfo(Empty request, ServerCallContext? context)
  {
    var assembly = Assembly.GetEntryAssembly()?.GetName();
    return Task.FromResult(new ServerInfoResponse
    {
      ServerName = assembly?.Name ?? "",
      Version = assembly?.Version?.ToString() ?? "",
      Ready = startup.IsReady,
      DemoMode = AresConfig.DemoMode
    });
  }

  [Authorize(Policy = StatusAccessPolicy)]
  public override Task GetServerStatusStream(Empty request, IServerStreamWriter<ServerStatusResponse> stream, ServerCallContext? context)
  {
    var updates = ServerStatusHelper.ServerStatusSubject.Select(status =>
    {
      var snapshot = status.Clone();
      snapshot.Ready = startup.IsReady;
      snapshot.DemoMode = AresConfig.DemoMode;
      return snapshot;
    });
    return GrpcStreams.WriteAsync(updates, stream, context?.CancellationToken ?? CancellationToken.None);
  }
}

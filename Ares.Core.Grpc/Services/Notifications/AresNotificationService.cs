using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services.Notifications;

public sealed class AresNotificationService(IAresNotificationRepo repository) : AresNotificationRpc.AresNotificationRpcBase
{
  public const string ClientIdHeader = "x-ares-client-id";
  private readonly object _gate = new();
  private readonly ISubject<AresNotification> _published = Subject.Synchronize(new Subject<AresNotification>());
  private readonly Dictionary<(string Issuer, string Subject), HashSet<string>> _read = new();

  public override Task Subscribe(SubscriptionRequest request, IServerStreamWriter<AresNotification> stream, ServerCallContext? context)
  {
    var caller = GetCaller(context, request.ClientId);
    return GrpcStreams.WriteAsync(_published.Select(notification => ForCaller(notification, caller)),
      stream, context?.CancellationToken ?? CancellationToken.None);
  }

  public override Task<NotificationsList> GetUpdatedNotificationList(Empty request, ServerCallContext? context)
  {
    var caller = GetCaller(context);
    lock(_gate)
      return Task.FromResult(new NotificationsList { Notifications = { repository.Select(item => ForCaller(item, caller)) } });
  }

  public override Task<Empty> MarkRead(MarkNotificationReadRequest request, ServerCallContext context)
  {
    var caller = GetCaller(context) ?? throw ClientIdRequired();
    lock(_gate)
    {
      if(!repository.Any(item => item.UniqueId == request.NotificationId))
        throw new RpcException(new Status(StatusCode.NotFound, "Notification not found."));
      GetReadSet(caller).Add(request.NotificationId);
    }
    return Task.FromResult(new Empty());
  }

  public override Task<Empty> MarkAllRead(Empty request, ServerCallContext context)
  {
    var caller = GetCaller(context) ?? throw ClientIdRequired();
    lock(_gate)
      GetReadSet(caller).UnionWith(repository.Select(item => item.UniqueId));
    return Task.FromResult(new Empty());
  }

  public Task SendNotification(AresNotification notification)
  {
    var snapshot = notification.Clone();
    if(string.IsNullOrEmpty(snapshot.UniqueId))
      snapshot.UniqueId = Guid.NewGuid().ToString();
    lock(_gate)
    {
      repository.Add(snapshot);
      _published.OnNext(snapshot);
    }
    return Task.CompletedTask;
  }

  private AresNotification ForCaller(AresNotification source, (string Issuer, string Subject)? caller)
  {
    lock(_gate)
    {
      var copy = source.Clone();
      if(caller.HasValue)
        copy.IsRead = _read.TryGetValue(caller.Value, out var marked) && marked.Contains(source.UniqueId);
      return copy;
    }
  }

  private HashSet<string> GetReadSet((string Issuer, string Subject) caller)
  {
    if(!_read.TryGetValue(caller, out var marked))
    {
      marked = new HashSet<string>(StringComparer.Ordinal);
      _read.Add(caller, marked);
    }
    return marked;
  }

  private static (string Issuer, string Subject)? GetCaller(ServerCallContext? context, string? subscriptionClientId = null)
  {
    if(context is null)
      return null;
    var principal = context.GetHttpContext().User;
    var subject = principal.FindFirst("sub");
    if(principal.Identity?.IsAuthenticated == true && subject is not null)
      return (principal.FindFirst("iss")?.Value ?? subject.Issuer, subject.Value);
    var clientId = context.RequestHeaders.GetValue(ClientIdHeader) ?? subscriptionClientId;
    return Guid.TryParse(clientId, out var id) ? ("", id.ToString()) : null;
  }

  private static RpcException ClientIdRequired()
    => new(new Status(StatusCode.InvalidArgument, $"Supply a UUID in the {ClientIdHeader} metadata header."));
}

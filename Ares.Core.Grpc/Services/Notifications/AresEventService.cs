using System.Threading.Tasks;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services.Notifications;

public sealed class AresEventService(AresNotificationService notifications) : AresEvent.AresEventBase
{
  public override async Task<NotificationResponse> GetAllNotifications(NotificationRequest request, ServerCallContext context)
    => new() { Notifications = { (await notifications.GetUpdatedNotificationList(new Empty(), context)).Notifications } };

  public override Task GetNotificationStream(NotificationRequest request, IServerStreamWriter<AresNotification> stream, ServerCallContext context)
    => notifications.Subscribe(new SubscriptionRequest(), stream, context);
}

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

internal static class GrpcStreams
{
  public static async Task WriteAsync<T>(
    IObservable<T> source,
    IServerStreamWriter<T> writer,
    CancellationToken cancellationToken)
  {
    var queue = System.Threading.Channels.Channel.CreateBounded<T>(new BoundedChannelOptions(128)
    {
      SingleReader = true,
      FullMode = BoundedChannelFullMode.Wait
    });
    using var subscription = source.Subscribe(
      value =>
      {
        if(!queue.Writer.TryWrite(value))
          queue.Writer.TryComplete(new RpcException(new Status(StatusCode.ResourceExhausted, "The stream consumer fell behind.")));
      },
      error => queue.Writer.TryComplete(error),
      () => queue.Writer.TryComplete());

    await foreach(var value in queue.Reader.ReadAllAsync(cancellationToken))
      await writer.WriteAsync(value, cancellationToken);
  }
}

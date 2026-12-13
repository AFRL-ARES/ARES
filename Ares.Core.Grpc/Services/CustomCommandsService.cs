using System;
using System.Linq;
using System.Threading.Tasks;
using Ares.Core.CustomCommands;
using Ares.Datamodel.Automation;
using Ares.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Ares.Core.Grpc.Services;

public sealed class CustomCommandsService(ICustomCommandPersistenceService commands) : AresCustomCommands.AresCustomCommandsBase
{
  public override async Task<CustomCommandList> List(Empty request, ServerCallContext context)
    => new()
    {
      Commands =
      {
        (await commands.GetSummariesAsync()).Select(command => new CustomCommandListItem
        {
          Id = command.Id.ToString(),
          Name = command.Name,
          Description = command.Description,
          InputSummary = command.InputSummary,
          OutputSummary = command.OutputSummary
        })
      }
    };

  public override async Task<CustomCommandVersion> Get(ResourceId request, ServerCallContext context)
    => await commands.GetAsync(ParseId(request.Id))
      ?? throw new RpcException(new Status(StatusCode.NotFound, "Custom command not found."));

  public override async Task<ResourceId> Save(SaveCustomCommandRequest request, ServerCallContext context)
  {
    if(request.Command is null)
      throw new RpcException(new Status(StatusCode.InvalidArgument, "A custom command is required."));
    Guid? id = request.HasId ? ParseId(request.Id) : null;
    if(id.HasValue && await commands.GetAsync(id.Value) is null)
      throw new RpcException(new Status(StatusCode.NotFound, "Custom command not found."));
    try
    {
      var savedId = await commands.SaveAsync(id, request.Command);
      return new ResourceId { Id = savedId.ToString() };
    }
    catch(ArgumentException error)
    {
      throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message));
    }
  }

  public override async Task<Empty> Delete(ResourceId request, ServerCallContext context)
  {
    await commands.DeleteAsync(ParseId(request.Id));
    return new Empty();
  }

  private static Guid ParseId(string value)
    => Guid.TryParse(value, out var id) && id != Guid.Empty
      ? id
      : throw new RpcException(new Status(StatusCode.InvalidArgument, "A valid custom command ID is required."));
}

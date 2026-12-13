using System.Linq;
using System.Threading.Tasks;
using Ares.Services;
using AresScript.ScriptAnalysis;
using Grpc.Core;
using WireSemanticToken = Ares.Services.ScriptSemanticToken;

namespace Ares.Core.Grpc.Services;

public partial class AresScriptingService
{
  public override Task<ReferencesResponse> GetReferences(ReferencesRequest request, ServerCallContext context)
  {
    RequirePosition(request.CursorLine, request.CursorColumn);
    var locations = AresScriptAnalysis.FindReferences(request.Script, request.CursorLine, request.CursorColumn,
      request.Identifier, request.IncludeDefinition, context.CancellationToken);
    return Task.FromResult(new ReferencesResponse { Locations = { locations } });
  }

  public override async Task<SignatureHelpResponse> GetSignatureHelp(SignatureHelpRequest request, ServerCallContext context)
  {
    RequirePosition(request.CursorLine, request.CursorColumn);
    var environment = await _environmentBuilder.Build();
    var signature = await AresScriptAnalysis.GetSignatureHelpAsync(environment, request.Script,
      request.CursorLine, request.CursorColumn, context.CancellationToken);
    return new SignatureHelpResponse { SignatureHelp = signature };
  }

  public override Task<ScriptSemanticTokensResponse> GetSemanticTokens(ScriptSemanticTokensRequest request, ServerCallContext context)
  {
    var tokens = AresScriptAnalysis.BuildSemanticTokens(request.Script).Select(token => new WireSemanticToken
    {
      Line = token.Line,
      Column = token.StartColumn,
      Length = token.Length,
      Kind = token.Type switch
      {
        ScriptSemanticTokenType.Variable => ScriptSemanticTokenKind.Variable,
        ScriptSemanticTokenType.Function => ScriptSemanticTokenKind.Function,
        _ => ScriptSemanticTokenKind.Unspecified
      }
    });
    return Task.FromResult(new ScriptSemanticTokensResponse { Tokens = { tokens } });
  }

  private static void RequirePosition(int line, int column)
  {
    if(line < 1 || column < 1)
      throw new RpcException(new Status(StatusCode.InvalidArgument, "Script positions are one-based."));
  }
}

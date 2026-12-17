using Ares.Core.Execution.Executors;
using Ares.Datamodel;
using Ares.Datamodel.Extensions;
using Ares.Datamodel.Factories;
using Ares.Datamodel.Templates;
using AresScript.Symbols;

namespace Ares.Core.Scripting;

public class SystemSymbolProvider() : ISymbolProvider
{
  public async Task<IScriptSymbol[]> GetSymbols()
  {
    var systemCommands = SystemOperationCatalog.Definitions;
    var symbols = new List<IScriptSymbol>();
    var systemCmdFunctionFields = new Dictionary<string, AresSystemFunctionSymbol>();

    foreach(var sysCommand in systemCommands)
    {
      var sanitizedName = ScriptIdentifierHelper.SanitizeIdentifier(sysCommand.DisplayName);
      var functionId = $"system::{sanitizedName}";
      var body = new AresFunctionDelegate(async (args, token) =>
      {
        if(args.Count > (sysCommand.Parameters?.Count ?? 0))
          throw new InvalidOperationException($"Function '{functionId}' expected at most {sysCommand.Parameters?.Count ?? 0} arguments but got {args.Count}.");

        // Don't use the sanitized command name
        var result = await SystemOperationExecutor.Execute(sysCommand.Operation, args.Select((arg, idx) => new Parameter
        {
          LiteralSource = new LiteralParameterSource { Value = arg },
          Index = idx,
          Metadata = sysCommand.Parameters?.ElementAtOrDefault(idx) ?? new ParameterMetadata(),
          UniqueId = Guid.NewGuid().ToString()
        }).ToList(),
        token.CancellationToken);

        if(!result.Success)
        {
          throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(result.Error)
              ? $"Device command '{sysCommand.DisplayName}' failed."
              : result.Error);
        }

        return result.Result ?? AresValueHelper.CreateUnit();
      });

      var inputSchema = new AresStructSchema();
      foreach(var parameter in sysCommand.Parameters)
        inputSchema.Fields[parameter.Name] = parameter.Schema;

      var outputSchema = sysCommand.OutputSchema ?? AresSchemaBuilder.Entry(AresDataType.Unit).Build();
      var functionSymbol = new AresSystemFunctionSymbol(Guid.NewGuid().ToString(),
        sanitizedName, 
        body, 
        inputSchema, 
        outputSchema, 
        Namespace: string.Empty,
        ParentName: $"system")
      {
        Documentation = sysCommand.Description
      };

      symbols.Add(functionSymbol);
      systemCmdFunctionFields[sanitizedName] = functionSymbol;
    }

    return symbols.ToArray();
  }
}
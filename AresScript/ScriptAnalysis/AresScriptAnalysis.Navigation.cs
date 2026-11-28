using Antlr4.Runtime;
using Ares.Datamodel.Scripting;
using AresScript.Environment;
using AresScript.Generated;

namespace AresScript.ScriptAnalysis;

public static partial class AresScriptAnalysis
{
  public static IReadOnlyList<SymbolLocation> FindReferences(
    string script, int line, int column, string? identifier, bool includeDefinition, CancellationToken cancellationToken)
  {
    var tokens = NavigationTokens(script);
    var parser = new AresLangParser(tokens);
    parser.RemoveErrorListeners();
    var program = parser.program();
    var visitor = new ReferenceVisitor(cancellationToken);
    visitor.Visit(program);

    var target = visitor.Occurrences.FirstOrDefault(item =>
      item.Token.Line == line && column >= item.Token.Column + 1 && column <= item.Token.Column + item.Token.Text.Length + 1
      && (string.IsNullOrEmpty(identifier) || item.Token.Text == identifier));
    if(target is null)
      return [];

    var targetKey = Resolve(target);
    return visitor.Occurrences
      .Where(item => item.Token.Text == target.Token.Text && item.ParentIdentifier == target.ParentIdentifier && Resolve(item) == targetKey && (includeDefinition || !item.Definition))
      .OrderBy(item => item.Token.TokenIndex)
      .Select(item =>
      {
        var location = new SymbolLocation
        {
          Identifier = item.Token.Text,
          Range = new ScriptRange
          {
            StartLine = item.Token.Line,
            StartColumn = item.Token.Column + 1,
            EndLine = item.Token.Line,
            EndColumn = item.Token.Column + item.Token.Text.Length + 1
          }
        };
        if(item.ParentIdentifier is not null)
          location.ParentIdentifier = item.ParentIdentifier;
        return location;
      }).ToArray();

    ReferenceScope Resolve(ReferenceOccurrence item)
    {
      var binding = item.ParentIdentifier?.Split('.', 2)[0] ?? item.Token.Text;
      for(var scope = item.Scope; scope is not null; scope = scope.Parent)
      {
        if(scope.Definitions.Contains(binding))
          return scope;
      }
      return visitor.Root;
    }
  }

  public static async Task<SignatureHelp?> GetSignatureHelpAsync(
    AresScriptEnvironment environment, string script, int line, int column, CancellationToken cancellationToken)
  {
    var stream = NavigationTokens(script);
    stream.Fill();
    var tokens = stream.GetTokens().Where(token => token.Channel == TokenConstants.DefaultChannel &&
      (token.Line < line || token.Line == line && token.Column < column - 1)).ToArray();

    var stack = new Stack<CallFrame>();
    for(var index = 0; index < tokens.Length; index++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      var token = tokens[index];
      switch(token.Type)
      {
        case AresLangLexer.LPAREN:
          var previous = index > 0 ? tokens[index - 1] : null;
          var isDefinition = index >= 2 && tokens[index - 2].Type == AresLangLexer.DEF;
          var function = previous?.Type == AresLangLexer.ID && !isDefinition ? previous : null;
          stack.Push(new CallFrame(function));
          break;
        case AresLangLexer.LBRACK:
        case AresLangLexer.LBRACE:
          stack.Push(new CallFrame(null));
          break;
        case AresLangLexer.RPAREN:
        case AresLangLexer.RBRACK:
        case AresLangLexer.RBRACE:
          stack.TryPop(out _);
          break;
        default:
          if(token.Text == "," && stack.TryPeek(out var frame))
          {
            frame.ArgumentIndex++;
            frame.Keyword = null;
          }
          else if(token.Text == "=" && index > 0 && tokens[index - 1].Type == AresLangLexer.ID && stack.TryPeek(out var argument))
          {
            argument.Keyword = tokens[index - 1].Text;
          }
          break;
      }
    }

    var call = stack.FirstOrDefault(frame => frame.Function is not null);
    if(call?.Function is not { } name)
      return null;
    var metadata = await BuildSymbolMetadataAsync(environment, script, name.Line, name.Column + 1, name.Text);
    cancellationToken.ThrowIfCancellationRequested();
    if(metadata.FunctionShape is not { } shape)
      return null;

    var signature = new FunctionSignature { ReturnSchema = shape.OutputSchema };
    if(metadata.HasDocumentation)
      signature.Documentation = metadata.Documentation;
    if(shape.InputSchema is not null)
    {
      foreach(var field in shape.InputSchema.Fields)
        signature.Parameters.Add(new SignatureParameter { Name = field.Key, Schema = field.Value });
    }
    var label = string.Join(", ", signature.Parameters.Select(parameter => $"{parameter.Name}: {parameter.Schema.Type}"));
    signature.Label = shape.OutputSchema is null ? $"{name.Text}({label})" : $"{name.Text}({label}) -> {shape.OutputSchema.Type}";
    var help = new SignatureHelp { ActiveSignature = 0, Signatures = { signature } };
    var active = call.Keyword is null
      ? call.ArgumentIndex
      : signature.Parameters.ToList().FindIndex(parameter => parameter.Name == call.Keyword);
    if(active >= 0 && active < signature.Parameters.Count)
      help.ActiveParameter = active;
    return help;
  }

  private static CommonTokenStream NavigationTokens(string script)
  {
    var input = script.EndsWith('\n') ? script : script + "\n";
    var lexer = new AresIndentationLexer(new AntlrInputStream(input));
    lexer.RemoveErrorListeners();
    return new CommonTokenStream(lexer);
  }

  private sealed class CallFrame(IToken? function)
  {
    public IToken? Function { get; } = function;
    public int ArgumentIndex { get; set; }
    public string? Keyword { get; set; }
  }

  private sealed class ReferenceScope(ReferenceScope? parent)
  {
    public ReferenceScope? Parent { get; } = parent;
    public HashSet<string> Definitions { get; } = new(StringComparer.Ordinal);
  }

  private sealed record ReferenceOccurrence(IToken Token, ReferenceScope Scope, bool Definition, string? ParentIdentifier);

  private sealed class ReferenceVisitor(CancellationToken cancellationToken) : AresLangBaseVisitor<object?>
  {
    private ReferenceScope? _scope;

    public ReferenceScope Root { get; } = new(null);
    public List<ReferenceOccurrence> Occurrences { get; } = [];

    private ReferenceScope Scope => _scope ?? Root;

    public override object? VisitFunctionDeclaration(AresLangParser.FunctionDeclarationContext context)
    {
      Add(context.ID()?.Symbol, DefinitionKind.Declaration);
      return InScope(
        () =>
        {
          if(context.parameterList() is { } parameters)
          {
            foreach(var parameter in parameters.parameter())
              Add(parameter.ID()?.Symbol, DefinitionKind.Declaration);
          }
          return Visit(context.funcBlock());
        });
    }

    public override object? VisitLambdaSingleParam(AresLangParser.LambdaSingleParamContext context)
      => InScope(() =>
      {
        Add(context.ID()?.Symbol, DefinitionKind.Declaration);
        return Visit(context.expression());
      });

    public override object? VisitLambdaParamList(AresLangParser.LambdaParamListContext context)
      => InScope(() =>
      {
        foreach(var parameter in context.ID())
          Add(parameter.Symbol, DefinitionKind.Declaration);
        return Visit(context.expression());
      });

    public override object? VisitLValueId(AresLangParser.LValueIdContext context)
    {
      Add(context.ID()?.Symbol, DefinitionKind.FirstAssignment);
      return base.VisitLValueId(context);
    }

    public override object? VisitId(AresLangParser.IdContext context)
    {
      Add(context.ID()?.Symbol, DefinitionKind.Reference);
      return base.VisitId(context);
    }

    public override object? VisitMemberAccess(AresLangParser.MemberAccessContext context)
    {
      AddMember(context.ID()?.Symbol, context.expression()?.GetText());
      return base.VisitMemberAccess(context);
    }

    public override object? VisitLValueMember(AresLangParser.LValueMemberContext context)
    {
      AddMember(context.ID()?.Symbol, context.lvalue()?.GetText());
      return base.VisitLValueMember(context);
    }

    private void AddMember(IToken? token, string? parentIdentifier)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if(token is not null && token.TokenIndex >= 0 && !string.IsNullOrEmpty(parentIdentifier))
        Occurrences.Add(new ReferenceOccurrence(token, Scope, false, parentIdentifier));
    }

    private object? InScope(Func<object?> visit)
    {
      var previous = Scope;
      _scope = new ReferenceScope(previous);
      try
      {
        return visit();
      }
      finally
      {
        _scope = previous;
      }
    }

    private void Add(IToken? token, DefinitionKind kind)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if(token is null || token.TokenIndex < 0)
        return;
      var definition = kind switch
      {
        DefinitionKind.Reference => false,
        DefinitionKind.Declaration => Scope.Definitions.Add(token.Text),
        DefinitionKind.FirstAssignment => Scope.Definitions.Add(token.Text),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
      };
      Occurrences.Add(new ReferenceOccurrence(token, Scope, definition, null));
    }

    private enum DefinitionKind
    {
      Reference,
      Declaration,
      FirstAssignment
    }
  }
}

using Ares.Datamodel.Scripting;
using Ares.Datamodel;
using AresScript;
using AresCompletionItem = Ares.Datamodel.Scripting.CompletionItem;
using CompletionItemKind = BlazorMonaco.Languages.CompletionItemKind;
using MonacoCompletionItem = BlazorMonaco.Languages.CompletionItem;

namespace UI.Infrastructure.Monaco.Interops;

public static class CompletionItemExtensions
{
  public static MonacoCompletionItem ToMonacoCompletionItem(this AresCompletionItem completionItem)
  {
    ArgumentNullException.ThrowIfNull(completionItem);

    var label = completionItem.Label ?? string.Empty;
    var insertText = string.IsNullOrWhiteSpace(completionItem.InsertText) ? label : completionItem.InsertText;

    var item = new MonacoCompletionItem
    {
      LabelAsString = label,
      InsertText = insertText,
      Detail = BuildDetail(completionItem),
      DocumentationAsString = BuildDocumentation(completionItem),
      Kind = MapKind(completionItem.Metadata.Kind),
      FilterText = label,
      SortText = label,
    };

    if(IsSnippetText(insertText))
    {
      item.InsertTextRules = BlazorMonaco.Languages.CompletionItemInsertTextRule.InsertAsSnippet;
    }

    return item;
  }

  private static string BuildDetail(AresCompletionItem completionItem)
  {
    var metadata = completionItem.Metadata;
    if(metadata.ShapeCase != ScriptSymbolMetadata.ShapeOneofCase.FunctionShape)
      return metadata.Detail ?? string.Empty;

    var functionShape = metadata.FunctionShape;
    var inputs = functionShape.InputSchema?.Fields.Select(field =>
      $"{field.Key}{(field.Value.Optional ? "?" : string.Empty)}: {AresScriptSchemaFormatter.ToTypeHint(field.Value)}")
      ?? [];
    var signature = $"{completionItem.Label}({string.Join(", ", inputs)})";

    var output = functionShape.OutputSchema;
    if(output is not null && output.Type is not AresDataType.Unit and not AresDataType.UnspecifiedType)
      signature += $" -> {AresScriptSchemaFormatter.ToTypeHint(output)}";

    return signature;
  }

  private static string BuildDocumentation(AresCompletionItem completionItem)
  {
    var documentation = completionItem.Metadata.Documentation?.Trim() ?? string.Empty;
    var functionShape = completionItem.Metadata.FunctionShape;
    if(completionItem.Metadata.ShapeCase != ScriptSymbolMetadata.ShapeOneofCase.FunctionShape
      || functionShape.InputSchema is null)
    {
      return documentation;
    }

    var parameterDocumentation = functionShape.InputSchema.Fields
      .Where(field => !string.IsNullOrWhiteSpace(field.Value.Description))
      .Select(field => $"- **{field.Key}**: {field.Value.Description}")
      .ToArray();
    if(parameterDocumentation.Length == 0)
      return documentation;

    var arguments = string.Join("\n", parameterDocumentation);
    return string.IsNullOrWhiteSpace(documentation)
      ? $"Arguments:\n{arguments}"
      : $"{documentation}\n\nArguments:\n{arguments}";
  }

  private static CompletionItemKind MapKind(SymbolKind kind)
  {
    return kind switch
    {
      SymbolKind.Device => CompletionItemKind.Class,
      SymbolKind.Planner => CompletionItemKind.Module,
      SymbolKind.Analyzer => CompletionItemKind.Interface,
      SymbolKind.Function => CompletionItemKind.Function,
      SymbolKind.Variable => CompletionItemKind.Variable,
      SymbolKind.Struct => CompletionItemKind.Struct,
      SymbolKind.Keyword => CompletionItemKind.Keyword,
      SymbolKind.Type => CompletionItemKind.TypeParameter,
      _ => CompletionItemKind.Text
    };
  }

  private static bool IsSnippetText(string text)
  {
    return !string.IsNullOrWhiteSpace(text) && text.Contains('$', StringComparison.Ordinal);
  }
}

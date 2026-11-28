using AresScript.Environment;
using AresScript.ScriptAnalysis;
using NUnit.Framework;

namespace AresScript.Tests;

public class NavigationTests
{
  [Test]
  public void ReferencesExcludeShadowedSymbolsAndOptionallyIncludeDefinition()
  {
    const string script = """
      count = 1
      def example(count):
          return count
      print(count)
      """;
    var inner = AresScriptAnalysis.FindReferences(script, 3, 12, "count", true, CancellationToken.None);
    var outer = AresScriptAnalysis.FindReferences(script, 4, 8, "count", false, CancellationToken.None);

    Assert.Multiple(() =>
    {
      Assert.That(inner.Select(location => location.Range.StartLine), Is.EqualTo(new[] { 2, 3 }));
      Assert.That(outer.Select(location => location.Range.StartLine), Is.EqualTo(new[] { 4 }));
    });
  }

  [Test]
  public void ReferencesDistinguishMembersOnDifferentReceivers()
  {
    const string script = """
      a = { value: 1 }
      b = { value: 2 }
      print(a.value)
      print(b.value)
      a.value = 3
      """;
    var references = AresScriptAnalysis.FindReferences(script, 3, 11, "value", true, CancellationToken.None);
    Assert.Multiple(() =>
    {
      Assert.That(references.Select(location => location.Range.StartLine), Is.EqualTo(new[] { 3, 5 }));
      Assert.That(references.Select(location => location.ParentIdentifier), Is.All.EqualTo("a"));
    });
  }

  [Test]
  public async Task SignatureHelpResolvesNamedArgumentInIncompleteCall()
  {
    const string script = """
      def add(left, right):
          return left + right
      add(right=2,
      """;
    var help = await AresScriptAnalysis.GetSignatureHelpAsync(new AresScriptEnvironment(), script,
      3, 12, CancellationToken.None);

    Assert.That(help, Is.Not.Null);
    Assert.Multiple(() =>
    {
      Assert.That(help!.Signatures.Single().Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "left", "right" }));
      Assert.That(help.ActiveParameter, Is.EqualTo(1));
    });
  }
}

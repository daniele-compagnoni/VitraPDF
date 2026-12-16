using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class LaunchRequestTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-launch").FullName;

    public LaunchRequestTests()
    {
        File.WriteAllText(Path.Combine(_folder, "a.pdf"), "");
        File.WriteAllText(Path.Combine(_folder, "b.pdf"), "");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(LaunchVerb.Open, new[] { "a.pdf", "b.pdf" })]
    [InlineData(LaunchVerb.Desk, new[] { "--desk", "a.pdf", "b.pdf" })]
    [InlineData(LaunchVerb.Merge, new[] { "--merge", "a.pdf", "b.pdf" })]
    public void ReadsTheVerbAndTheFiles(LaunchVerb verb, string[] arguments)
    {
        var request = LaunchRequest.Parse(arguments, _folder);
        Assert.Equal(verb, request.Verb);
        Assert.Equal([Path.Combine(_folder, "a.pdf"), Path.Combine(_folder, "b.pdf")], request.Files);
    }

    [Theory]
    [InlineData(LaunchVerb.Open)]
    [InlineData(LaunchVerb.Desk)]
    [InlineData(LaunchVerb.Merge)]
    public void SurvivesBeingHandedToTheRunningCopy(LaunchVerb verb)
    {
        var request = new LaunchRequest(verb, [Path.Combine(_folder, "b.pdf")]);
        var back = LaunchRequest.Parse(request.ToArguments(), Path.GetTempPath());
        Assert.Equal(verb, back.Verb);
        Assert.Equal(request.Files, back.Files);
    }

    [Fact]
    public void IgnoresWhatIsNotAPdfThatExists() =>
        Assert.Empty(LaunchRequest.Parse(["--merge", "missing.pdf", "notes.txt"], _folder).Files);
}

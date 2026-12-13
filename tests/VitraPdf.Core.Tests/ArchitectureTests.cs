using System.Reflection;
using Xunit;

namespace VitraPdf.Core.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Core_depends_only_on_the_dotnet_base_libraries()
    {
        var references = Assembly.Load("VitraPdf.Core").GetReferencedAssemblies();

        Assert.All(references, reference => Assert.StartsWith("System", reference.Name));
    }
}

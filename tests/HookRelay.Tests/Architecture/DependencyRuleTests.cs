using HookRelay.Tests.Helpers;

namespace HookRelay.Tests.Architecture;

public class DependencyRuleTests
{
    private static readonly string[] Forbidden =
        ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Microsoft.Extensions", "Hangfire",
         "HookRelay.Infrastructure", "HookRelay.Web", "HookRelay.Worker"];

    [Fact]
    public void Core_references_only_the_BCL()
    {
        var refs = typeof(HookRelay.Core.Entities.WebhookEndpoint).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!).ToList();
        Assert.DoesNotContain(refs, r => Forbidden.Any(f => r.StartsWith(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void Core_csproj_has_no_package_or_project_references()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoRoot.Path, "src/HookRelay.Core/HookRelay.Core.csproj"));
        Assert.DoesNotContain("PackageReference", csproj);
        Assert.DoesNotContain("ProjectReference", csproj);
    }

    [Fact]
    public void No_csproj_declares_a_package_version()
    {
        var offenders = Directory.EnumerateFiles(RepoRoot.Path, "*.csproj", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("Version=\"")).ToList();
        Assert.Empty(offenders);
    }
}

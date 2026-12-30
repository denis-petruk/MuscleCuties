using Xunit;

namespace MuscleCuties.Core.Tests;

/// <summary>P13 placeholder source check: the membership price and trial copy never appear as bound values
/// in the app while the screen stays unreachable and no pricing decision exists.</summary>
public sealed class ProfilePlaceholderContractTests
{
    [Fact]
    public void Membership_price_and_trial_placeholders_are_not_bound_in_the_app()
    {
        var root = FindRepositoryRoot();
        var uiRoot = Path.Combine(root, "src", "MuscleCuties.UI");
        var offenders = Directory.EnumerateFiles(uiRoot, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("CA$12.99", StringComparison.Ordinal) ||
                       text.Contains("7 days free", StringComparison.OrdinalIgnoreCase);
            })
            .Select(path => Path.GetRelativePath(root, path))
            .ToArray();

        Assert.Empty(offenders);
    }

    private static string FindRepositoryRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "MuscleCuties.sln")) ||
                Directory.Exists(Path.Combine(current, ".git")))
                return current;
            current = Directory.GetParent(current)?.FullName;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root starting from '{AppContext.BaseDirectory}'.");
    }
}

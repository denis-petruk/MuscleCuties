using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Every text in the delete-account dialogs has a Russian entry in the runtime catalog.</summary>
public sealed class DeleteAccountDialogTests
{
    private static readonly Regex LiteralCall = new("T\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*\\)", RegexOptions.Singleline);

    [Fact]
    public void EveryDeleteAccountDialogTextHasARussianCatalogEntry()
    {
        var page = ReadSource("Pages", "Profile", "ProfilePage.xaml.cs");
        var catalog = ReadSource("Services", "Localization", "UiTextCatalog.RuntimeText.cs");
        var start = page.IndexOf("private async void OnDeleteAccountClicked", StringComparison.Ordinal);
        Assert.True(start >= 0, "OnDeleteAccountClicked not found");
        var end = page.IndexOf("/// <summary>", start + 1, StringComparison.Ordinal);
        var body = end > start ? page[start..end] : page[start..];

        var texts = LiteralCall.Matches(body).Select(m => m.Groups[1].Value).Distinct().ToArray();
        Assert.Contains("This action cannot be undone. It deletes this account's cloud and local records and photos. Other accounts on this device remain. You will see an error if cleanup is incomplete.", texts);

        foreach (var text in texts)
        {
            var match = Regex.Match(catalog, $"\\[\"{Regex.Escape(text)}\"\\] = \"([^\"]*)\"");
            Assert.True(match.Success, $"No catalog entry for: {text}");
            Assert.Matches("[А-Яа-яЁё]", match.Groups[1].Value);
        }
    }

    private static string ReadSource(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { SourceDirectory(), "..", "..", "src", "MuscleCuties.UI" }.Concat(parts).ToArray()));

    private static string SourceDirectory([CallerFilePath] string thisFile = "") => Path.GetDirectoryName(thisFile)!;
}

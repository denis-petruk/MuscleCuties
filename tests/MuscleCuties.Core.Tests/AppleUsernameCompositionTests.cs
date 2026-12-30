using MuscleCuties.Core.Domain.Auth;

namespace MuscleCuties.Core.Tests;

/// <summary>The username an Apple account gets from the name Apple released: first_last.</summary>
public sealed class AppleUsernameCompositionTests
{
    [Fact]
    public void ComposesFirstAndLastNameWithAnUnderscore()
    {
        Assert.Equal("denis_petruk", AuthInputValidator.ComposeFirstLastNameUsername("Denis", "Petruk"));
        Assert.Equal("ada_lovelace", AuthInputValidator.ComposeFirstLastNameUsername("  ADA ", " Lovelace  "));
    }

    [Fact]
    public void RemovesAccentsAndPunctuationInsteadOfRejectingTheName()
    {
        Assert.Equal("jose_munoz", AuthInputValidator.ComposeFirstLastNameUsername("José", "Muñoz"));
        Assert.Equal("anne-marie_dupont", AuthInputValidator.ComposeFirstLastNameUsername("Anne-Marie", "Dupont"));
        Assert.Equal("obrien_obrien", AuthInputValidator.ComposeFirstLastNameUsername("O'Brien", "O'Brien"));
    }

    [Fact]
    public void ReturnsEmptyWhenEitherNameIsMissingSoNoUsernameIsInvented()
    {
        Assert.Equal(string.Empty, AuthInputValidator.ComposeFirstLastNameUsername(null, "Petruk"));
        Assert.Equal(string.Empty, AuthInputValidator.ComposeFirstLastNameUsername("Denis", "  "));
        Assert.Equal(string.Empty, AuthInputValidator.ComposeFirstLastNameUsername("!!!", "???"));
    }

    [Fact]
    public void FitsTheStoredUsernameLimitAndStaysValid()
    {
        var username = AuthInputValidator.ComposeFirstLastNameUsername(
            "Maximilianus", "Wolfeschlegelsteinhausenbergerdorff");

        Assert.True(username.Length <= 30, username);
        Assert.StartsWith("maximilianus_", username, StringComparison.Ordinal);
        Assert.True(AuthInputValidator.IsValidUsername(username), username);
    }
}

using System.Runtime.CompilerServices;
using MuscleCuties.UI.ViewModels.Auth;
using MuscleCuties.UseCases.Features.Account.Recovery;
using MuscleCuties.UseCases.Features.Account.Recovery.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The reset page asks for an email only, and says what is wrong in the language of the app.</summary>
public sealed class PasswordRecoveryEmailTests
{
    [Theory]
    [InlineData("Ui_Auth_Error_RecoveryEmailRequired", "Ui_Auth_Error_RecoveryEmailRequired")]
    [InlineData("RATE_LIMITED", "Ui_Auth_Error_StartRecovery")]
    [InlineData(null, "Ui_Auth_Error_StartRecovery")]
    public async Task ARefusedStartShowsATextTheCatalogKnows(string? refusal, string shown)
    {
        using var viewModel = new PasswordRecoveryViewModel(new RefusingRecovery(refusal), () => Task.CompletedTask)
        {
            EmailOrUsername = "synthetic-name"
        };

        await viewModel.StartRecoveryCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsStep1);
        Assert.Equal(shown, viewModel.ErrorMessage);
        foreach (var catalog in new[] { "UiTextCatalog", "RussianUiText" })
            Assert.Contains($"[\"{shown}\"] = ", ReadCatalog($"{catalog}.NutritionProfileAuth.cs"), StringComparison.Ordinal);
    }

    private static string ReadCatalog(string name, [CallerFilePath] string thisFile = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "MuscleCuties.UI",
            "Services", "Localization", name));

    private sealed class RefusingRecovery(string? refusal) : IAccountRecoveryUseCase
    {
        public Task<AccountRecoveryStartResult> StartAsync(StartAccountRecoveryRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AccountRecoveryStartResult(false, null, null, null, 0, refusal));
        public Task<AccountRecoveryStartResult> ResendAsync(ResendAccountRecoveryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AccountRecoveryVerifyResult> VerifyAsync(VerifyAccountRecoveryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AccountPasswordResetResult> ResetAsync(ResetAccountPasswordRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void ClearSession(string? email = null) { }
    }
}

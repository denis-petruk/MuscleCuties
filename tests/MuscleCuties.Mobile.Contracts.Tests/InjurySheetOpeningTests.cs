using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Workout.Injury;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The injury sheet opens with the list it knows; a late or failed read never blocks or empties it.</summary>
public sealed class InjurySheetOpeningTests
{
    [Fact]
    public async Task Known_list_is_there_at_once_and_a_failed_refresh_keeps_it()
    {
        var injuries = new LateInjuries();
        injuries.Loads.Enqueue(Task.FromResult<IReadOnlyList<WorkoutInjuryLogDto>>([Knee]));
        var late = new TaskCompletionSource<IReadOnlyList<WorkoutInjuryLogDto>>();
        injuries.Loads.Enqueue(late.Task);
        using var log = new InjuryLogViewModel(injuries, () => Task.CompletedTask);
        await log.WarmAsync();
        await log.WarmAsync();

        var opening = log.OpenModalAsync(() => Assert.Single(log.ActiveInjuries));
        Assert.False(log.IsBusy);
        Assert.False(log.ShowWaitingNote);
        Assert.True(log.ToggleAddFormCommand.CanExecute(null));

        late.SetException(new HttpRequestException("offline"));
        await opening;

        Assert.Single(log.ActiveInjuries);
        Assert.True(log.IsLoadError);
        Assert.False(log.HasActionError);
    }

    [Fact]
    public async Task First_open_lets_the_form_open_and_the_late_list_leaves_it_alone()
    {
        var injuries = new LateInjuries();
        var late = new TaskCompletionSource<IReadOnlyList<WorkoutInjuryLogDto>>();
        injuries.Loads.Enqueue(late.Task);
        using var log = new InjuryLogViewModel(injuries, () => Task.CompletedTask);

        var opening = log.OpenModalAsync(() => { });
        Assert.True(log.ShowWaitingNote);
        log.ToggleAddFormCommand.Execute(null);
        log.SelectSiteCommand.Execute(log.AvailableSites[0]);
        late.SetResult([Knee]);
        await opening;

        Assert.True(log.ShowAddForm);
        Assert.Equal(log.AvailableSites[0].Flag, log.SelectedSiteFlag);
        Assert.Single(log.ActiveInjuries);
        Assert.False(log.ShowWaitingNote);
    }

    [Fact]
    public async Task The_sheet_title_names_what_is_open_and_only_the_list_explains_restrictions()
    {
        var injuries = new LateInjuries();
        injuries.Loads.Enqueue(Task.FromResult<IReadOnlyList<WorkoutInjuryLogDto>>([Knee]));
        using var log = new InjuryLogViewModel(injuries, () => Task.CompletedTask);
        await log.WarmAsync();
        var changed = new List<string?>();
        log.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal("Injury_LogTitle", log.SheetTitle);
        Assert.True(log.ShowsRestrictionNote);

        log.ToggleAddFormCommand.Execute(null);
        Assert.Equal(log.FormTitle, log.SheetTitle);
        Assert.Equal("Injury_Log_FormNew", log.SheetTitle);
        Assert.False(log.ShowsRestrictionNote);
        Assert.Contains(nameof(log.SheetTitle), changed);
        Assert.Contains(nameof(log.ShowsRestrictionNote), changed);

        log.CancelEditCommand.Execute(null);
        log.EditInjuryCommand.Execute(log.ActiveInjuries[0]);
        Assert.Equal("Injury_Log_FormEdit", log.SheetTitle);

        log.CancelEditCommand.Execute(null);
        Assert.Equal("Injury_LogTitle", log.SheetTitle);
    }

    [Theory]
    [InlineData("en-US", "1 December 2026")]
    [InlineData("ru-RU", "1 декабря 2026")]
    public void A_chosen_date_is_read_in_words(string culture, string expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            Assert.Equal(expected, DisplayFormat.DateWithFullMonth(new DateTime(2026, 12, 1)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task A_saved_injury_shows_its_start_with_the_month_in_words()
    {
        var injuries = new LateInjuries();
        injuries.Loads.Enqueue(Task.FromResult<IReadOnlyList<WorkoutInjuryLogDto>>([Knee]));
        using var log = new InjuryLogViewModel(injuries, () => Task.CompletedTask);
        await log.WarmAsync();
        Assert.Equal(DisplayFormat.Date(new DateOnly(2026, 12, 1)), log.ActiveInjuries[0].SinceText);
    }

    /// <summary>The questions stand on the sheet, every answer has one shape, and the figures sit under the thumb's stops.</summary>
    [Fact]
    public void The_form_has_no_boxes_and_its_scale_follows_the_thumb()
    {
        var content = XDocument.Load(Path.Combine(Controls(), "InjuryLogContent.xaml"));
        var form = Assert.Single(content.Descendants(), item =>
            item.Name.LocalName == "VerticalStackLayout" && (string?)item.Attribute("IsVisible") == "{Binding ShowAddForm}");
        Assert.DoesNotContain(form.Descendants(), item => (string?)item.Attribute("Style") == "{StaticResource CardPrimary}");
        Assert.DoesNotContain(form.Descendants(), item => item.Attribute("Compact") is not null);
        Assert.Equal(10, form.Descendants().Count(item => item.Name.LocalName == "InjuryChoiceChip"));

        var scale = Assert.Single(form.Descendants(), item => item.Name.LocalName == "AbsoluteLayout").Elements().ToList();
        Assert.Equal(["0", "1", "2", "3", "4", "5"], scale.Select(item => (string?)item.Attribute("Text")));
        Assert.Equal(["0,0,32,AutoSize", "0.2,0,32,AutoSize", "0.4,0,32,AutoSize", "0.6,0,32,AutoSize", "0.8,0,32,AutoSize", "1,0,32,AutoSize"],
            scale.Select(item => (string?)item.Attribute("AbsoluteLayout.LayoutBounds")));

        var sheet = XDocument.Load(Path.Combine(Controls(), "InjuryLogModal.xaml"));
        Assert.DoesNotContain(sheet.Descendants(), item => ((string?)item.Attribute("BackgroundColor"))?.Contains("CardSurface", StringComparison.Ordinal) == true);
        Assert.Single(sheet.Descendants(), item => item.Name.LocalName == "ScrollEdgeFade");
        Assert.Single(sheet.Descendants(), item => (string?)item.Attribute("Command") == "{Binding ToggleAddFormCommand}");
    }

    private static string Controls([CallerFilePath] string source = "") => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(source)!, "..", "..", "src", "MuscleCuties.UI", "Controls", "Injury"));

    private static readonly WorkoutInjuryLogDto Knee = new(1, WorkoutInjurySite.Knee, WorkoutInjuryStatus.Recovering, 3,
        new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), true);

    private sealed class LateInjuries : IWorkoutInjuryUseCase
    {
        public Queue<Task<IReadOnlyList<WorkoutInjuryLogDto>>> Loads { get; } = new();
        public Task<IReadOnlyList<WorkoutInjuryLogDto>> GetAllInjuriesAsync(CancellationToken ct = default) => Loads.Dequeue();
        public Task RefreshPlanAfterInjuryChangeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkoutInjuryImpactDto> GetImpactAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveInjuryAsync(SaveWorkoutInjuryInput input, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ClearInjuryAsync(int injuryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteInjuryAsync(int injuryId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

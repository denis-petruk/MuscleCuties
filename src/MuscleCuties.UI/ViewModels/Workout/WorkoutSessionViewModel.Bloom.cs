using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.Storage;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Workout;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>B33 preview and B37 technique presentation for the session intro and live set.</summary>
public partial class WorkoutSessionViewModel
{
    [ObservableProperty] private bool _isTechniqueVisible;
    [ObservableProperty] private string _techniqueExerciseName = string.Empty;
    [ObservableProperty] private string _techniqueTargetsText = string.Empty;
    [ObservableProperty] private string _techniqueSupportText = string.Empty;
    [ObservableProperty] private bool _isTechniqueLive;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTechniqueLoop))]
    private string _techniqueLoopFile = string.Empty;
    [ObservableProperty] private string _techniquePosterFile = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLiveLoop))]
    [NotifyPropertyChangedFor(nameof(ShowLiveStill))]
    private string _liveLoopFile = string.Empty;
    [ObservableProperty] private string _livePosterFile = string.Empty;

    /// <summary>The loop of the exercise after this one, loaded ahead during a set or a rest.</summary>
    [ObservableProperty] private string _nextLoopFile = string.Empty;

    /// <summary>True when the technique sheet plays this exercise's own loop in the art card.</summary>
    public bool HasTechniqueLoop => !string.IsNullOrWhiteSpace(TechniqueLoopFile);

    /// <summary>The still of the technique sheet while no loop plays there: the poster, else the muscle map figure.</summary>
    [ObservableProperty] private TileArt? _techniqueFigure;

    /// <summary>True when the live set card plays the current exercise's own loop.</summary>
    public bool HasLiveLoop => !string.IsNullOrWhiteSpace(LiveLoopFile);

    /// <summary>True when the live set card shows the still because no loop is delivered.</summary>
    public bool ShowLiveStill => !HasLiveLoop;

    /// <summary>The still of the current exercise: its poster, else its muscle map.</summary>
    [ObservableProperty] private TileArt? _livePicture;

    /// <summary>True while the preview rows and the live set may play their loops; covered by the technique sheet stops them.</summary>
    public bool IsExerciseLoopRequested => !IsTechniqueVisible;

    partial void OnIsTechniqueVisibleChanged(bool value) =>
        OnPropertyChanged(nameof(IsExerciseLoopRequested));

    private int _techniqueExerciseId;

    private static readonly ConcurrentDictionary<string, bool> ArtFileExistsCache = new(StringComparer.Ordinal);

    /// <summary>The still of what comes up after the rest, shown in the rest bar.</summary>
    public TileArt? RestPicture
    {
        get
        {
            if (RestUpExercise is not { } exercise) return null;
            var isDay = Application.Current?.RequestedTheme != AppTheme.Dark;
            return Still(ResolveExerciseArt(exercise.ExerciseId, isDay));
        }
    }

    /// <summary>Resolves the live set card's own loop and still for the current exercise and the loop to load ahead.</summary>
    partial void ApplyLiveArt()
    {
        var isDay = Application.Current?.RequestedTheme != AppTheme.Dark;
        var art = CurrentExercise is { } exercise ? ResolveExerciseArt(exercise.ExerciseId, isDay) : null;
        LiveLoopFile = art?.LoopFile ?? string.Empty;
        LivePosterFile = art?.PosterFile ?? string.Empty;
        LivePicture = art is null ? null : Still(art);
        NextLoopFile = CurrentExercise is not null && NextPendingExercise() is { } next
            ? ResolveExerciseArt(next.ExerciseId, isDay).LoopFile ?? string.Empty
            : string.Empty;
    }

    /// <summary>Picks the day or dusk files again after the appearance changes: a loop carries its own ground, so a
    /// stale one shows as a box on the new canvas.</summary>
    public void RefreshThemeArt()
    {
        ApplyLiveArt();
        if (IsTechniqueVisible)
            ApplyTechniqueArt();
        NotifyPreviewBloom();
    }

    private void ApplyTechniqueArt()
    {
        var isDay = Application.Current?.RequestedTheme != AppTheme.Dark;
        var art = ResolveExerciseArt(_techniqueExerciseId, isDay);
        TechniqueLoopFile = art.LoopFile ?? string.Empty;
        TechniquePosterFile = art.PosterFile ?? string.Empty;
        TechniqueFigure = HasTechniqueLoop ? null : Still(art);
    }

    private static TileArt Still(ExerciseArtResolution art) => art.StillFile is null
        ? ExerciseTileArt.ForFigure(art.ExerciseId)
        : ExerciseTileArt.ForExercise(art.ExerciseId);

    /// <summary>Resolves one exercise id to its own delivered art or text, logging the gap when a file is absent.</summary>
    internal static ExerciseArtResolution ResolveExerciseArt(int exerciseId, bool isDay) =>
        ExerciseAssetMap.Resolve(exerciseId, isDay, ArtAssetExists,
            gap => System.Diagnostics.Debug.WriteLine(gap));

    private static bool ArtAssetExists(string file) => ArtFileExistsCache.GetOrAdd(file, static name =>
    {
        try
        {
            return FileSystem.AppPackageFileExistsAsync(name).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return true;
        }
    });

    /// <summary>Numbered cues shown on the technique sheet.</summary>
    public ObservableCollection<TechniqueCueStep> TechniqueSteps { get; } = new();

    /// <summary>True when the technique sheet has numbered cues.</summary>
    public bool HasTechniqueSteps => TechniqueSteps.Count > 0;

    /// <summary>Primary verified target muscles, or empty when the plan names none.</summary>
    public string PreviewTargetsPrimary => PreviewData().Primary;

    /// <summary>Secondary target muscles, or empty when there are none.</summary>
    public string PreviewTargetsSecondary => PreviewData().Secondary;

    /// <summary>True when the plan names at least one verified target muscle.</summary>
    public bool HasPreviewTargets => !string.IsNullOrWhiteSpace(PreviewTargetsPrimary);

    /// <summary>The bodies for the session's main muscles, front before back; empty when no target resolves.</summary>
    public IReadOnlyList<MuscleMapStack> PreviewMaps => PreviewData().Maps;

    /// <summary>Spoken names of the muscles on the preview map, in English or Russian.</summary>
    public string PreviewMapDescription => PreviewData().Description;

    /// <summary>The preview target card's primary text.</summary>
    public string PreviewTargetsPrimaryText => HasPreviewTargets
        ? PreviewTargetsPrimary
        : UiTextCatalog.Get("Workout_Bloom_TargetsUnknown");

    /// <summary>The preview target card's secondary text.</summary>
    public string PreviewTargetsSecondaryText => HasPreviewTargets ? PreviewTargetsSecondary : string.Empty;

    /// <summary>True when the preview target card has secondary text.</summary>
    public bool HasPreviewTargetsSecondary => !string.IsNullOrWhiteSpace(PreviewTargetsSecondaryText);

    /// <summary>Raises the preview properties when the chosen activity changes.</summary>
    partial void OnSelectedActivityChanged(WorkoutActivitySectionItem? value) => NotifyPreviewBloom();

    private void NotifyPreviewBloom()
    {
        OnPropertyChanged(nameof(PreviewDurationValue));
        OnPropertyChanged(nameof(PreviewDurationUnit));
        OnPropertyChanged(nameof(PreviewExercisesCount));
        OnPropertyChanged(nameof(PreviewExercisesLabel));
        OnPropertyChanged(nameof(PreviewTargetsPrimary));
        OnPropertyChanged(nameof(PreviewTargetsSecondary));
        OnPropertyChanged(nameof(HasPreviewTargets));
        OnPropertyChanged(nameof(PreviewMaps));
        OnPropertyChanged(nameof(PreviewMapDescription));
        OnPropertyChanged(nameof(PreviewTargetsPrimaryText));
        OnPropertyChanged(nameof(PreviewTargetsSecondaryText));
        OnPropertyChanged(nameof(HasPreviewTargetsSecondary));
    }

    private (string Primary, string Secondary, IReadOnlyList<MuscleMapStack> Maps, string Description) PreviewData()
    {
        var exercises = SelectedActivity?.Exercises;
        if (exercises is not { Count: > 0 }) return (string.Empty, string.Empty, [], string.Empty);
        var muscles = exercises
            .Select(exercise => FormatMuscles(exercise.TargetMuscleText))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var primary = muscles.Count > 0 ? string.Join(", ", muscles.Take(2)) : string.Empty;
        var secondary = muscles.Count > 0 ? string.Join(", ", muscles.Skip(2)) : string.Empty;
        var isDay = Application.Current?.RequestedTheme != AppTheme.Dark;
        // A map never stands for an exercise whose muscle name is not shown. A single exercise keeps its own primary
        // muscles; a session shows its main muscles, primary at full strength and secondary lighter.
        var named = exercises.Where(exercise => !string.IsNullOrWhiteSpace(exercise.TargetMuscleText)).ToList();
        var layers = named
            .SelectMany(exercise => ResolveExerciseArt(exercise.ExerciseId, isDay).TargetLayers)
            .Where(layer => exercises.Count > 1 || layer.IsPrimary)
            .ToList();
        var maps = KittenArtAssets.ComposeMapStacks(layers, isDay);
        return (primary, secondary, maps, MapDescription(layers));
    }

    /// <summary>Opens B37 for one preview movement without starting a session or changing the plan.</summary>
    [RelayCommand]
    private void OpenPreviewTechnique(ActivityMovementRow? row)
    {
        if (row is null) return;
        ShowTechnique(row.Name, row.MuscleText, row.Cues, isLive: false, row.ExerciseId);
    }

    /// <summary>Opens B37 for the movement in the live set, keeping the timer and edits untouched.</summary>
    [RelayCommand]
    private void OpenLiveTechnique()
    {
        if (CurrentExercise is not { } exercise) return;
        var name = UiTextCatalog.TranslateRuntimeText(exercise.Name);
        ShowTechnique(name, exercise.TargetMuscleText, exercise.CueLines, isLive: true, exercise.ExerciseId);
    }

    /// <summary>Returns from B37 to the same preview or the same set.</summary>
    [RelayCommand]
    private void CloseTechnique() => IsTechniqueVisible = false;

    /// <summary>Reports pain on the live set after closing the technique sheet.</summary>
    [RelayCommand]
    private void TechniqueReportPain()
    {
        IsTechniqueVisible = false;
        ReportPainCommand.Execute(null);
    }

    private void ShowTechnique(string name, string? targets, IReadOnlyList<string> cues, bool isLive, int exerciseId)
    {
        TechniqueExerciseName = name;
        TechniqueTargetsText = FormatMuscles(targets);
        TechniqueSupportText = UiTextCatalog.Get("Workout_Bloom_Technique");
        IsTechniqueLive = isLive;
        _techniqueExerciseId = exerciseId;
        ApplyTechniqueArt();
        TechniqueSteps.Clear();
        var number = 1;
        foreach (var cue in cues)
            TechniqueSteps.Add(new TechniqueCueStep(number++, cue));
        OnPropertyChanged(nameof(HasTechniqueSteps));
        IsTechniqueVisible = true;
    }

    private static string FormatMuscles(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var parts = raw.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => RollingWorkoutInspection.InspectionLabel("Muscle", part))
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return string.Join(", ", parts);
    }

    /// <summary>Spoken map description: the label, then the primary muscles and the secondary ones drawn.</summary>
    private static string MapDescription(IReadOnlyList<MuscleMapLayer> layers)
    {
        if (layers.Count == 0) return string.Empty;
        var main = layers.Where(layer => layer.IsPrimary).Select(layer => RegionLabel(layer.Region)).Distinct().ToList();
        var also = layers.Where(layer => !layer.IsPrimary).Select(layer => RegionLabel(layer.Region))
            .Distinct().Except(main).ToList();
        var parts = new List<string> { UiTextCatalog.Get("Workout_Bloom_MapLabel") };
        if (main.Count > 0) parts.Add(UiTextCatalog.Format("Workout_Bloom_MapMain", string.Join(", ", main)));
        if (also.Count > 0) parts.Add(UiTextCatalog.Format("Workout_Bloom_MapAlso", string.Join(", ", also)));
        return string.Join(". ", parts);
    }

    private static string RegionLabel(KittenMapRegion region) => region switch
    {
        KittenMapRegion.Delts => UiTextCatalog.Get("Workout_Bloom_MapShoulders"),
        _ => RollingWorkoutInspection.InspectionLabel("Muscle", region switch
        {
            KittenMapRegion.Core => "Abs",
            KittenMapRegion.Abductors => "GluteMed",
            KittenMapRegion.RearDelts => "RearShoulders",
            _ => region.ToString()
        })
    };
}

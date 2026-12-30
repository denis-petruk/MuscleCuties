using System.Runtime.CompilerServices;
using System.Text.Json;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Exercise;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Every exercise in the seed catalog has its own short technique cues, in English and in Russian.</summary>
public sealed class ExerciseCuesTests
{
    private const string Filler = "Move with controlled tempo and steady breathing.";

    private static readonly IReadOnlyDictionary<int, string?> CatalogNotes = ReadCatalogNotes();

    [Fact]
    public void Every_catalog_exercise_has_three_or_four_cues_in_both_languages()
    {
        Assert.Equal(CatalogNotes.Keys.Order(), ExerciseCues.All.Select(entry => entry.ExerciseId).Order());
        Assert.All(ExerciseCues.All, entry =>
        {
            Assert.InRange(entry.English.Length, 3, 4);
            Assert.Equal(entry.English.Length, entry.Russian.Length);
        });
    }

    [Fact]
    public void No_two_exercises_share_their_cues()
    {
        Assert.Equal(ExerciseCues.All.Count, ExerciseCues.All.Select(entry => string.Join('\n', entry.English)).Distinct().Count());
        Assert.Equal(ExerciseCues.All.Count, ExerciseCues.All.Select(entry => string.Join('\n', entry.Russian)).Distinct().Count());
    }

    [Fact]
    public void Each_cue_is_one_short_plain_line_in_its_own_language()
    {
        foreach (var entry in ExerciseCues.All)
        {
            foreach (var cue in entry.English.Concat(entry.Russian))
            {
                Assert.True(cue.Length is > 0 and <= 90, $"{entry.ExerciseId}: {cue}");
                Assert.False(cue.Contains('\u2014') || cue.Contains('\u2013') || cue.Contains('\n'), $"{entry.ExerciseId}: {cue}");
                Assert.EndsWith(".", cue, StringComparison.Ordinal);
            }
            Assert.All(entry.English, cue => Assert.DoesNotMatch("[А-Яа-яЁё]", cue));
            Assert.All(entry.Russian, cue => Assert.Matches("[А-Яа-яЁё]{3}", cue));
        }
    }

    /// <summary>The three exercises whose catalog note asks her to check the set-up still say so, in a cue of its own.</summary>
    [Theory]
    [InlineData(106, "sliders on a smooth floor", "слайдеры")]
    [InlineData(110, "secure anchor at mid-torso height", "Надёжно закрепите эспандер")]
    [InlineData(110, "Don't use a door or your foot", "Не цепляйте эспандер за дверь")]
    [InlineData(111, "secure anchor behind you", "Надёжно закрепите эспандер")]
    public void A_safety_condition_in_the_catalog_note_keeps_its_own_cue(int id, string english, string russian)
    {
        Assert.Single(ExerciseCues.For(id, CatalogNotes[id], russian: false), cue => cue.Contains(english, StringComparison.Ordinal));
        Assert.Single(ExerciseCues.For(id, CatalogNotes[id], russian: true), cue => cue.Contains(russian, StringComparison.Ordinal));
    }

    [Fact]
    public void The_written_cues_replace_every_note_the_catalog_has_today()
    {
        foreach (var (id, note) in CatalogNotes)
            foreach (var sent in new[] { note, Filler, null })
                Assert.Equal(ExerciseCues.All.Single(entry => entry.ExerciseId == id).English,
                    ExerciseCues.For(id, sent, russian: false));
    }

    [Fact]
    public void A_note_the_app_has_not_seen_is_shown_as_its_own_cue_before_the_others()
    {
        var cues = ExerciseCues.For(16, "Use the rack with safety arms. Ask for a spotter.", russian: false);
        Assert.Equal("Use the rack with safety arms. Ask for a spotter.", cues[0]);
        Assert.Equal(ExerciseCues.For(16, null, russian: false), cues.Skip(1));
    }

    [Fact]
    public void An_unknown_exercise_shows_what_the_server_sent()
    {
        Assert.Equal(["Keep elbows close.", "Breathe out."],
            ExerciseCues.For(9001, "Keep elbows close. Breathe out.", russian: false));
        Assert.Equal([Filler], ExerciseCues.For(9001, Filler, russian: false));
        Assert.Empty(ExerciseCues.For(9001, null, russian: false));
    }

    [Fact]
    public void The_tips_fold_numbers_the_cues_and_drops_the_filler_only_where_cues_exist()
    {
        const string quick = "Brace your core and keep each rep controlled.";
        var known = new WorkoutExerciseItem { ExerciseId = 16, TechniqueNotes = Filler, QuickTipsText = quick };
        Assert.False(known.HasQuickTips);
        Assert.StartsWith("1. ", known.CuesText, StringComparison.Ordinal);
        Assert.Equal(known.CueLines.Count, known.CuesText.Split('\n').Length);
        Assert.DoesNotContain(Filler, known.CuesText, StringComparison.Ordinal);

        var unknown = new WorkoutExerciseItem { ExerciseId = 9001, TechniqueNotes = "Keep elbows close.", QuickTipsText = quick };
        Assert.True(unknown.HasQuickTips);
        Assert.Equal("Keep elbows close.", unknown.CuesText);
        Assert.Equal("Why it is here.", new WorkoutExerciseItem { ExerciseId = 9001, Description = "Why it is here." }.CuesText);
    }

    private static Dictionary<int, string?> ReadCatalogNotes([CallerFilePath] string source = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src",
            "MuscleCuties.Infrastructure.PostgreSql", "Persistence", "Seed", "CanonicalCatalogManifest.json")));
        return document.RootElement.GetProperty("entityTypes").EnumerateArray()
            .First(entity => entity.GetProperty("entityType").GetString() == "Exercise")
            .GetProperty("rows").EnumerateArray()
            .Select((row, index) => (Id: index + 1, Note: row.GetProperty("techniqueNotes").GetString()))
            .ToDictionary(row => row.Id, row => row.Note);
    }
}

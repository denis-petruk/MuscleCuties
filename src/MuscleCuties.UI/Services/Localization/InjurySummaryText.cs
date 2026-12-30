using System.Text.RegularExpressions;

namespace MuscleCuties.UI.Services.Localization;

/// <summary>Translates the Train injury banner summary, which the server sends as English text such as</summary>
/// "Foot (Acute), Knee (Recovering) -- 3 exercises blocked". Each site and status is translated on its own.</summary>
internal static class InjurySummaryText
{
    private static readonly Regex Summary = new(
        @"^(?<sites>[^(),]+ \((?:Acute|Recovering)\)(?:, [^(),]+ \((?:Acute|Recovering)\))*)(?: -- (?<blocked>\d+) exercises blocked)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Site = new(@"(?<site>[^(),\s][^(),]*) \((?<status>[A-Za-z]+)\)", RegexOptions.CultureInvariant);

    /// <summary>The injured places alone, in her language: "knee, low back". Empty when the text is not an injury summary.</summary>
    internal static string Places(string english, Func<string, string> translate)
    {
        var match = Summary.Match(english);
        return match.Success
            ? string.Join(", ", Site.Matches(match.Groups["sites"].Value)
                .Select(site => translate(site.Groups["site"].Value).ToLower(CultureInfo.CurrentCulture)))
            : string.Empty;
    }

    /// <summary>Returns false and the input when the text is not an injury summary.</summary>
    internal static bool TryTranslate(string english, Func<string, string> translate, string blockedFormat, out string translated)
    {
        var match = Summary.Match(english);
        if (!match.Success)
        {
            translated = english;
            return false;
        }

        var sites = Site.Matches(match.Groups["sites"].Value).Select(site =>
        {
            var status = site.Groups["status"].Value;
            status = char.ToUpperInvariant(status[0]) + status[1..].ToLowerInvariant();
            return $"{translate(site.Groups["site"].Value)} ({translate(status).ToLowerInvariant()})";
        });
        translated = string.Join(", ", sites);
        if (match.Groups["blocked"].Success)
            translated += " — " + string.Format(CultureInfo.InvariantCulture, blockedFormat, match.Groups["blocked"].Value);
        return true;
    }
}

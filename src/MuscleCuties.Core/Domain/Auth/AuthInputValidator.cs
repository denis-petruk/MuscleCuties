using System.Globalization;
using System.Text;

namespace MuscleCuties.Core.Domain.Auth;

/// <summary>Takes the field limits the validator enforces, so the caller cannot quietly use looser ones.</summary>
public static class AuthInputValidator
{
    public const string PasswordRequirementsMessage =
        "Password needs 8+ characters with uppercase, lowercase, number, and symbol.";

    public const string UsernameRequirementsMessage =
        "Username must be 3-30 characters using letters, numbers, underscores, or hyphens.";

    public const string OtpCodeRequirementsMessage =
        "Please enter a valid 6-digit verification code.";

    /// <summary>Trims and case-folds the address to its stored form, so one account cannot be created twice.</summary>
    public static string NormalizeEmail(string? email)
    {
        return email?.Trim().ToLowerInvariant() ?? string.Empty;
    }

    /// <summary>Strips the spaces people type into a code, so a pasted code still verifies.</summary>
    public static string NormalizeOtpCode(string? code)
    {
        return code?.Trim().Replace(" ", "", StringComparison.Ordinal) ?? string.Empty;
    }

    /// <summary>Whether the code is the expected length and digits only.</summary>
    public static bool IsValidOtpCode(string? code)
    {
        var cleanCode = NormalizeOtpCode(code);
        return cleanCode.Length == 6 && cleanCode.All(static digit => digit is >= '0' and <= '9');
    }

    /// <summary>Validates and normalises the code in one step, answering false without throwing.</summary>
    public static bool TryValidateOtpCode(string? code, out string normalizedCode, out string errorMessage)
    {
        normalizedCode = NormalizeOtpCode(code);
        if (normalizedCode.Length != 6 || !normalizedCode.All(static digit => digit is >= '0' and <= '9'))
        {
            errorMessage = OtpCodeRequirementsMessage;
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    // Validates username format: 3-30 characters, alphanumeric, underscores, hyphens, periods.
    /// <summary>Whether the username meets the stored length and character limits.</summary>
    public static bool IsValidUsername(string? username)
    {
        var value = username?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length is < 3 or > 30 || value.Any(char.IsWhiteSpace))
            return false;

        if (value.StartsWith('.') || value.EndsWith('.') || value.StartsWith('-') || value.EndsWith('-'))
            return false;

        return value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');
    }

    /// <summary>
    ///     The username a first and last name produce: <c>first_last</c>, lower-cased and reduced to the
    ///     characters a username allows. Empty when either name is missing, so the caller must not invent one.
    /// </summary>
    public static string ComposeFirstLastNameUsername(string? firstName, string? lastName)
    {
        var first = NormalizeNamePart(firstName);
        var last = NormalizeNamePart(lastName);
        if (first.Length == 0 || last.Length == 0)
            return string.Empty;

        const int maximumLength = 30;
        var maximumNameCharacters = (maximumLength - 1) / 2;
        if (first.Length > maximumNameCharacters)
            first = first[..maximumNameCharacters];
        if (last.Length > maximumNameCharacters)
            last = last[..maximumNameCharacters];

        return IsValidUsername($"{first}_{last}") ? $"{first}_{last}" : string.Empty;
    }

    /// <summary>Keeps the letters and digits of one name, lower-cased, so an accent or punctuation cannot break the username.</summary>
    private static string NormalizeNamePart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(character);
            if (char.IsLetterOrDigit(lower) || lower is '_' or '-' or '.')
                builder.Append(lower);
        }

        return builder.ToString().Trim('_', '-', '.');
    }

    /// <summary>Whether the address is well formed enough to deliver a code to.</summary>
    public static bool IsValidEmail(string? email)
    {
        var value = email?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254 || value.Any(char.IsWhiteSpace))
            return false;

        var atIndex = value.IndexOf('@');
        if (atIndex <= 0 || atIndex != value.LastIndexOf('@') || atIndex == value.Length - 1)
            return false;

        var user = value[..atIndex];
        var host = value[(atIndex + 1)..];

        if (user.Length > 64 || user.StartsWith('.') || user.EndsWith('.') ||
            user.Contains("..", StringComparison.Ordinal))
            return false;

        if (host.Length < 3 || host.StartsWith('.') || host.EndsWith('.') ||
            host.Contains("..", StringComparison.Ordinal))
            return false;

        var dotIndex = host.IndexOf('.', StringComparison.Ordinal);
        if (dotIndex <= 0 || dotIndex == host.Length - 1)
            return false;

        return true;
    }

    // Enforces 8+ non-whitespace characters with at least one lowercase, uppercase, digit, and symbol.
    /// <summary>Whether the password meets the strength policy, so a weak one is refused before hashing.</summary>
    public static bool IsStrongPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8 || password.Any(char.IsWhiteSpace))
            return false;

        return password.Any(char.IsLower) &&
               password.Any(char.IsUpper) &&
               password.Any(char.IsDigit) &&
               password.Any(character => !char.IsLetterOrDigit(character));
    }

    /// <summary>Checks that the repeated password matches and reports why it does not.</summary>
    public static bool TryValidatePasswordConfirmation(
        string? password,
        string? confirmPassword,
        out string errorMessage,
        string mismatchMessage = "Passwords do not match.")
    {
        if (!IsStrongPassword(password))
        {
            errorMessage = PasswordRequirementsMessage;
            return false;
        }

        if (password != confirmPassword)
        {
            errorMessage = mismatchMessage;
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }
}

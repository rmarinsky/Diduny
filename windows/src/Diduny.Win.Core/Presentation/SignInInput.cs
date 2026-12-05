namespace Diduny.Win.Core.Presentation;

/// <summary>The email and code fields of the email sign-in (spec 07 section 4.1).</summary>
public static class SignInInput
{
    public const int CodeLength = 6;

    /// <summary>Port of: AuthService.isValidEmail (Diduny/Core/Services/AuthService.swift).</summary>
    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrEmpty(email) || email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var parts = email.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0)
        {
            return false;
        }

        var domain = parts[1].Split('.');
        return domain.Length >= 2 && domain.All(p => p.Length > 0);
    }

    /// <summary>Keeps only ASCII digits, at most six (the code is 6 ASCII digits).</summary>
    public static string NormalizeCode(string? text) =>
        new((text ?? string.Empty).Where(char.IsAsciiDigit).Take(CodeLength).ToArray());

    /// <summary>The Mac checks the code when the sixth digit is typed.</summary>
    public static bool IsCompleteCode(string? code) => code is { Length: CodeLength } && code.All(char.IsAsciiDigit);
}

namespace Chaff;

internal static class HelpLinks
{
    /// <summary>Each rule's page under docs/rules: what it flags, the better version, and what its fix (if any) does.</summary>
    public static string For(string diagnosticId) => "https://github.com/peterdrier/chaff/blob/main/docs/rules/" + diagnosticId + ".md";
}

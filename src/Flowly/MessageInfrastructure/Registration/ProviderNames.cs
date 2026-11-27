namespace Flowly.MessageInfrastructure.Registration;

internal static class ProviderNames
{
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static bool AreEqual(string providerName, string otherProviderName)
        => string.Equals(providerName, otherProviderName, StringComparison.OrdinalIgnoreCase);
}

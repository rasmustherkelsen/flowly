namespace Flowly.Jobs.Senders;

internal static class JobSubmitValues
{
    public static void ValidateCorrelationId(string? correlationId, string paramName)
    {
        if (correlationId is null)
        {
            return;
        }

        ThrowIfBlankOrTooLong(correlationId, JobSubmitOptions.CorrelationIdMaxLength, "correlation id", paramName);

        if (!IsAllPrintableAscii(correlationId))
        {
            throw new ArgumentException("The job correlation id may only contain printable ASCII characters (space to '~').", paramName);
        }
    }

    public static void ValidateSubmittedBy(string? submittedBy, string paramName)
    {
        if (submittedBy is null)
        {
            return;
        }

        ThrowIfBlankOrTooLong(submittedBy, JobSubmitOptions.SubmittedByMaxLength, "submitter", paramName);

        if (ContainsControlCharacter(submittedBy))
        {
            throw new ArgumentException("The job submitter may not contain control characters.", paramName);
        }
    }

    public static string? FromIdentityProvider(IJobSubmitterIdentityProvider identityProvider)
    {
        var submittedBy = identityProvider.GetSubmittedBy();

        if (submittedBy is not null && !IsValidSubmittedBy(submittedBy))
        {
            throw new InvalidOperationException(
                $"The job submitter identity provider '{identityProvider.GetType().Name}' returned a submitter that is empty, whitespace, longer than " +
                $"{JobSubmitOptions.SubmittedByMaxLength} characters or contains control characters. Return null when there is no submitter.");
        }

        return submittedBy;
    }

    public static string? NullIfInvalidSubmittedBy(string? submittedBy) => submittedBy is not null && IsValidSubmittedBy(submittedBy) ? submittedBy : null;

    public static string? NullIfInvalidCorrelationId(string? correlationId)
        => correlationId is not null && IsWithinLimits(correlationId, JobSubmitOptions.CorrelationIdMaxLength) && IsAllPrintableAscii(correlationId)
            ? correlationId
            : null;

    private static void ThrowIfBlankOrTooLong(string value, int maxLength, string description, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"The job {description} cannot be empty or whitespace. Use null to leave it unset.", paramName);
        }

        if (value.Length > maxLength)
        {
            throw new ArgumentException($"The job {description} is {value.Length} characters long; at most {maxLength} are allowed.", paramName);
        }
    }

    private static bool IsValidSubmittedBy(string submittedBy)
        => IsWithinLimits(submittedBy, JobSubmitOptions.SubmittedByMaxLength) && !ContainsControlCharacter(submittedBy);

    private static bool IsWithinLimits(string value, int maxLength) => !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private static bool IsAllPrintableAscii(string value)
    {
        foreach (var character in value.AsSpan())
        {
            if (character is < ' ' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var character in value.AsSpan())
        {
            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }
}

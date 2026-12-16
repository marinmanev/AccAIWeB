namespace AccAI.Data.Services;

/// <summary>Thrown when a save is refused. Errors are user facing (Bulgarian) messages.</summary>
public sealed class ValidationFailedException(IReadOnlyList<string> errors)
    : Exception(string.Join(Environment.NewLine, errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

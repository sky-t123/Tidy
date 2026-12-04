using Tidy.Core.Scanning;

namespace Tidy.Core.Planning;

/// <summary>One earlier exchange in the conversation, so follow-up requests make sense.</summary>
public sealed record ChatTurn(string Role, string Content); // Role: "user" or "assistant"

public interface IPlanner
{
    /// <summary>Produce a cleanup plan for the user's request. Throws <see cref="PlannerException"/> with a user-friendly message on failure.</summary>
    Task<CleanupPlan> PlanAsync(
        string userRequest,
        ScanResult scan,
        IReadOnlyList<ChatTurn>? history = null,
        CancellationToken cancellationToken = default);
}

public sealed class PlannerException : Exception
{
    public PlannerException(string friendlyMessage, Exception? inner = null) : base(friendlyMessage, inner) { }
}

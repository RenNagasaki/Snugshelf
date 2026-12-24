using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons;

/// <summary>A refused addon service call: status, code, English message (the problem <c>title</c>) and the site text (D173).</summary>
public sealed record AddonProblem(int Status, string Code, string Message, ProblemText? Text = null) : IProblemOutcome
{
    IReadOnlyList<ProblemField>? IProblemOutcome.Fields => null;

    /// <summary>The same refusal from another problem outcome (a download failure, for example).</summary>
    public static AddonProblem From(IProblemOutcome failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(failure.Status, failure.Code ?? ProblemCodes.ForStatus(failure.Status), failure.Message ?? "The addon action was refused.", failure.Text);
    }
}

/// <summary>
/// Either the value or the problem of an addon service call: installer, pre-load, data deletion, admin, repository,
/// key, index and update services.
/// </summary>
public sealed record AddonOutcome<T>(T? Value, AddonProblem? Problem)
{
    public bool Succeeded => Problem is null;

    public static implicit operator AddonOutcome<T>(T value) => new(value, null);

    public static implicit operator AddonOutcome<T>(AddonProblem problem) => new(default, problem);
}

namespace Snugshelf.Server.Startup;

/// <summary>Bereitschaft für <c>/health/ready</c>: grün nach dem Start, rot ab dem Beginn des Shutdowns (§9).</summary>
public interface IReadiness
{
    bool IsReady { get; }

    void MarkReady();

    void MarkNotReady();
}

public sealed class Readiness : IReadiness
{
    private volatile bool _ready;

    public bool IsReady => _ready;

    public void MarkReady() => _ready = true;

    public void MarkNotReady() => _ready = false;
}

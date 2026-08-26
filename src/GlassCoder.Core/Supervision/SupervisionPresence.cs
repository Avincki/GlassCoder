namespace GlassCoder.Core.Supervision;

/// <summary>
/// Whether a run is currently held at the barrier, for whatever is on screen (workplan task 95).
/// <para>
/// A worker blocked at the barrier with nothing on screen is an application that looks hung. The
/// first slow deliberation would send somebody to debug the wrong subsystem entirely - which is the
/// most expensive kind of missing sentence, because it costs an afternoon rather than a step.
/// </para>
/// <para>
/// A shared singleton on the terms <c>PresentationMode</c> and <c>RuntimeEvidence</c> already use:
/// the loop writes from a background thread, the shell reads on the UI thread, and the marshalling
/// is the shell's business rather than this class's.
/// </para>
/// </summary>
public sealed class SupervisionPresence
{
    private readonly Lock _gate = new();
    private string? _trigger;

    /// <summary>Raised whenever the barrier is entered or left. May arrive on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether a worker is being held right now.</summary>
    public bool Waiting
    {
        get
        {
            lock (_gate)
            {
                return _trigger is not null;
            }
        }
    }

    /// <summary>What it is being held on, when it is.</summary>
    public string? Trigger
    {
        get
        {
            lock (_gate)
            {
                return _trigger;
            }
        }
    }

    /// <summary>
    /// Holds the barrier open for as long as the returned handle lives. Disposed on every path out
    /// of a deliberation, including the ones that throw - a presence that outlives its wait would
    /// leave a permanent "waiting" on a shell whose run finished ten minutes ago.
    /// </summary>
    /// <param name="trigger">The condition being deliberated on.</param>
    public IDisposable Hold(string trigger)
    {
        lock (_gate)
        {
            _trigger = trigger;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return new Release(this);
    }

    private void Clear()
    {
        lock (_gate)
        {
            _trigger = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Release(SupervisionPresence presence) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            presence.Clear();
        }
    }
}

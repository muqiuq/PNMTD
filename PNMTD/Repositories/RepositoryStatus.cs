namespace PNMTD.Repositories;

/// <summary>
/// What the app last heard from the git service (docs/git-repositories-plan.md §4.5, §5.9): whether it answers and since when it doesn't,
/// and the volume's storage. The fetch task asks every minute; the list's storage updates it too. Pages ask it before calling the git
/// service, so a linked page doesn't wait for one that is down.
/// </summary>
public sealed class RepositoryStatus
{
    private readonly object gate = new();
    private bool? available;
    private DateTime? unavailableSince;
    private GitStorage? storage;
    private DateTime? storageAt;

    /// <summary>Null before the first answer or failure; then whether it answered last time.</summary>
    public bool? Available
    {
        get
        {
            lock (gate)
            {
                return available;
            }
        }
    }

    public DateTime? UnavailableSince
    {
        get
        {
            lock (gate)
            {
                return unavailableSince;
            }
        }
    }

    /// <summary>The volume as last read, and when.</summary>
    public (GitStorage? Storage, DateTime? At) Storage
    {
        get
        {
            lock (gate)
            {
                return (storage, storageAt);
            }
        }
    }

    /// <summary>Not known to be down: true before the first check too, so a call is tried.</summary>
    public bool MayAnswer => Available != false;

    public void Answered()
    {
        lock (gate)
        {
            available = true;
            unavailableSince = null;
        }
    }

    public void Failed(DateTime now)
    {
        lock (gate)
        {
            available = false;
            unavailableSince ??= now;
        }
    }

    public void Read(GitStorage value, DateTime now)
    {
        lock (gate)
        {
            storage = value;
            storageAt = now;
            available = true;
            unavailableSince = null;
        }
    }
}

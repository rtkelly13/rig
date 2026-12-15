namespace Rig.Core.ReviewQueue;

/// <summary>How far a running refresh has got.</summary>
/// <param name="Done">Repositories fetched so far.</param>
/// <param name="Total">Repositories the refresh reads.</param>
public sealed record RefreshProgress(int Done, int Total);

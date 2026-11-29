using System.Collections.Concurrent;
using Tagr.Core.Models;
using Tagr.Core.Scanning;

namespace Tagr.Core.Tagging;

public sealed record TagUpdate(TrackFile Track, TagData Target);

public sealed record UpdateFailure(string Path, string Message);

public sealed record UpdateOutcome(IReadOnlyList<TrackFile> Updated, IReadOnlyList<UpdateFailure> Failures);

/// <summary>Writes a batch of tag updates in parallel and records them for undo.</summary>
public sealed class UpdateService(UndoLog undoLog)
{
    public async Task<UpdateOutcome> ApplyAsync(
        IReadOnlyList<TagUpdate> updates,
        int maxParallelism,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var changes = updates.Where(u => !TagWriter.Same(u.Track.Current, u.Target)).ToList();

        // Record the batch first, so it can still be undone if the app is closed part way through.
        if (changes.Count > 0)
            undoLog.Save(changes.Select(u => new UndoEntry(u.Track.Path, u.Track.Current, u.Target)).ToList());

        var updated = new ConcurrentBag<TrackFile>();
        var failures = new ConcurrentBag<UpdateFailure>();
        var done = 0;
        progress?.Report(new ScanProgress(0, changes.Count));

        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallelism), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(changes, options, (u, _) =>
        {
            try
            {
                TagWriter.WriteChanges(u.Track.Path, u.Track.Current, u.Target);
                updated.Add(LibraryScanner.ReadTrack(u.Track.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
            {
                failures.Add(new UpdateFailure(u.Track.Path, ex.Message));
            }
            progress?.Report(new ScanProgress(Interlocked.Increment(ref done), changes.Count));
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return new UpdateOutcome(updated.ToList(), failures.ToList());
    }

    /// <summary>Reverses the most recent batch. Returns null if there is nothing to undo.</summary>
    public async Task<UpdateOutcome?> UndoLatestAsync(int maxParallelism, CancellationToken cancellationToken = default)
    {
        var latest = undoLog.LoadLatest();
        if (latest is null) return null;

        var updated = new ConcurrentBag<TrackFile>();
        var failures = new ConcurrentBag<UpdateFailure>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallelism), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(latest.Value.Entries, options, (e, _) =>
        {
            try
            {
                TagWriter.Restore(e);
                updated.Add(LibraryScanner.ReadTrack(e.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
            {
                failures.Add(new UpdateFailure(e.Path, ex.Message));
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        undoLog.Remove(latest.Value.File);
        return new UpdateOutcome(updated.ToList(), failures.ToList());
    }

    public bool CanUndo => undoLog.LoadLatest() is not null;
}

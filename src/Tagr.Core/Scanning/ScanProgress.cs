namespace Tagr.Core.Scanning;

/// <summary>Progress of a library scan. Total is 0 while files are still being found.</summary>
public readonly record struct ScanProgress(int Processed, int Total);

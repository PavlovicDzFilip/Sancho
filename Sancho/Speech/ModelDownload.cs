namespace Sancho.Speech;

// The file being downloaded now, its number among the missing files (from 1), how many files are missing, and the bytes so far out of
// the total, which is null when the server doesn't say how big the file is.
internal sealed record ModelDownload(string FileName, int FileNumber, int FileCount, long ReceivedBytes, long? TotalBytes);

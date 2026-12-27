using System;
using System.IO;

// Write in the destination directory so the final move stays on the same volume.
// The caller publishes the closed file with Move or Replace.
sealed class StagedFile : IDisposable
{
    internal readonly string FilePath;

    internal StagedFile(string folder, Action<FileStream> write)
    {
        FilePath = Path.Combine(folder, Path.GetRandomFileName());
        var stream = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            {
                write(stream);
                stream.Flush(true);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        // File.Delete also succeeds when the move already removed the source.
        File.Delete(FilePath);
    }
}

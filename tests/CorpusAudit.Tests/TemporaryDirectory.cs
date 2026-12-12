namespace CorpusAudit.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("chaff-corpus-test-").FullName;

    public void Dispose()
    {
        foreach (var file in new DirectoryInfo(Path).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.IsReadOnly)
                file.IsReadOnly = false;
        }
        Directory.Delete(Path, recursive: true);
    }
}

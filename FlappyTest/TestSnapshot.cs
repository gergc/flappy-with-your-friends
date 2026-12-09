using FlappyServer;

// Keep historical file formats as fixtures for the import parsers.
internal sealed class TestSnapshot(string path) : SnapshotStore
{
    public override bool IsFixture => true;
    public override string? Read() => File.Exists(path) ? File.ReadAllText(path) : null;

    public override void Write(string snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, snapshot);
        File.Move(temporary, path, overwrite: true);
    }
}

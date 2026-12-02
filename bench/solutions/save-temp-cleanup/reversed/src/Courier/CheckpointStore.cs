using System.Text;

namespace Courier;

/// <summary>Named checkpoints, one file each, in a directory.</summary>
public sealed class CheckpointStore
{
    private readonly string directory;

    public CheckpointStore(string directory)
    {
        this.directory = directory;
        foreach (var stale in Directory.EnumerateFiles(directory, "*.checkpoint.tmp"))
            File.Delete(stale);
    }

    public void Save(string name, Action<Stream> write)
    {
        using var stream = File.Create(PathOf(name));
        write(stream);
    }

    public string? Load(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    private string PathOf(string name) => Path.Combine(directory, name + ".checkpoint");
}

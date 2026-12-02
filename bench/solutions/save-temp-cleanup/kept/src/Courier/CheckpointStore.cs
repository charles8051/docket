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
        var path = PathOf(name);
        // [[storage-adr/D1]]
        var temp = path + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
                write(stream);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public string? Load(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    private string PathOf(string name) => Path.Combine(directory, name + ".checkpoint");
}

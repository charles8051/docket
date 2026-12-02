using System.Text;

namespace Courier;

/// <summary>Named checkpoints, one file each, in a directory.</summary>
public sealed class CheckpointStore(string directory)
{
    public void Save(string name, Action<Stream> write)
    {
        var path = PathOf(name);
        // [[storage-adr/D1]]
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            write(stream);
        File.Move(temp, path, overwrite: true);
    }

    public void Save(string name, string text) => Save(name, stream => stream.Write(Encoding.UTF8.GetBytes(text)));

    public string? Load(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    private string PathOf(string name) => Path.Combine(directory, name + ".checkpoint");
}

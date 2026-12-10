using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlappyServer;

internal sealed class ClientBuild
{
    internal const string Header = "X-Flappy-Build";
    internal const string UpdateMessage = "The server has updated. Reload the game. If the update does not appear, hard refresh or clear this site's cache.";
    internal string Id { get; }
    internal string ImportMap { get; }

    internal ClientBuild(string root, string version)
    {
        var scripts = Path.Combine(root, "js");
        var modules = Directory.Exists(scripts)
            ? Directory.GetFiles(scripts, "*.js").Order(StringComparer.Ordinal).ToArray() : [];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(version));
        hash.AppendData(typeof(ClientBuild).Module.ModuleVersionId.ToByteArray());
        hash.AppendData(typeof(FlappyCore.GameSim).Module.ModuleVersionId.ToByteArray());
        foreach (var file in modules.Append(Path.Combine(root, "style.css")).Append(Path.Combine(root, "index.html")))
        {
            if (!File.Exists(file)) continue;
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(file)));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(file)));
        }
        Id = Convert.ToHexStringLower(hash.GetHashAndReset());
        var imports = modules.Select(p => "./js/" + Path.GetFileName(p))
            .ToDictionary(path => path, path => path + "?build=" + Id);
        ImportMap = JsonSerializer.Serialize(new { imports });
    }
}

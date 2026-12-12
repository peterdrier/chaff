using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorpusAudit;

/// <summary>Temporarily pins global.json's sdk section and restores the original file bytes.</summary>
internal sealed class SdkPin(string path, byte[]? original) : IDisposable
{
    public static SdkPin? Apply(string repoDir, string? sdk)
    {
        if (sdk is null)
            return null;

        var path = Path.Combine(repoDir, "global.json");
        var file = new FileInfo(path);
        if (file.LinkTarget is not null)
            throw new InvalidOperationException($"Cannot temporarily pin SDK through symbolic link {path}.");

        byte[]? original = null;
        try
        {
            original = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
        }

        var root = new JsonObject();
        if (original is not null)
        {
            using var reader = new StreamReader(new MemoryStream(original), detectEncodingFromByteOrderMarks: true);
            root = JsonNode.Parse(reader.ReadToEnd(), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new JsonException($"{path} must contain a JSON object.");
        }

        root["sdk"] = new JsonObject { ["version"] = sdk, ["rollForward"] = "latestFeature", ["allowPrerelease"] = false };
        Replace(path, Encoding.UTF8.GetBytes(root.ToJsonString(Json.Options)));
        return new SdkPin(path, original);
    }

    public void Dispose()
    {
        if (original is null)
            File.Delete(path);
        else
            Replace(path, original);
    }

    private static void Replace(string path, byte[] contents)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

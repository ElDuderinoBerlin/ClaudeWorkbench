using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

// Chats refer to their images. The image data is stored once, however often a chat is saved.
internal sealed partial class ChatImages(string directory)
{
    private const string Prefix = "workbench-image:";
    private readonly string _folder = Path.Combine(directory, "images");

    [GeneratedRegex(@"\Adata:image/([a-z0-9]{1,10});base64,")]
    private static partial Regex DataUrl();

    [GeneratedRegex(@"\A[0-9A-F]{64}\.([a-z0-9]{1,10})\z")]
    private static partial Regex StoredName();

    // Replaces image data in a turn or chat by references. Unusual or unwritable images stay as they are.
    internal void Store(JToken token)
    {
        foreach (var image in Images(token))
        {
            var url = (string?)image["url"] ?? "";
            var header = DataUrl().Match(url.Length > 64 ? url[..64] : url);
            if (!header.Success) continue;
            try
            {
                var data = url[header.Length..];
                var bytes = Convert.FromBase64String(data);
                if (Convert.ToBase64String(bytes) != data) continue;
                var name = Convert.ToHexString(SHA256.HashData(bytes)) + "." + header.Groups[1].Value;
                var file = Path.Combine(_folder, name);
                if (!File.Exists(file))
                {
                    Directory.CreateDirectory(_folder);
                    var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temporary, bytes);
                        File.Move(temporary, file, true);
                    }
                    finally { File.Delete(temporary); }
                }
                image["url"] = Prefix + name;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        }
    }

    // The chat view compares the original data URLs, so they are restored for every reply.
    internal T Present<T>(T token) where T : JToken
    {
        var copy = (T)token.DeepClone();
        foreach (var image in Images(copy))
        {
            var url = (string?)image["url"] ?? "";
            if (!url.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            try
            {
                var name = StoredName().Match(url[Prefix.Length..]);
                if (!name.Success) throw new FileNotFoundException();
                image["url"] = $"data:image/{name.Groups[1].Value};base64,"
                    + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(_folder, name.Value)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                image.Replace(new JObject { ["type"] = "text", ["text"] = "[" + ClaudeLanguage.T("imageMissing") + "]" });
            }
        }
        return copy;
    }

    private static JObject[] Images(JToken token)
    {
        var turns = token["turns"] as JArray ?? new JArray();
        var items = token["items"] is JArray own ? own : (IEnumerable<JToken>)turns.SelectMany(turn => turn["items"] as JArray ?? new JArray());
        return items.SelectMany(item => item["content"] as JArray ?? new JArray()).OfType<JObject>()
            .Where(content => (string?)content["type"] == "image").ToArray();
    }
}

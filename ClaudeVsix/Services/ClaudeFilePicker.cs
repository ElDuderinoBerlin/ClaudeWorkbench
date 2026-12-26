using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClaudeWorkbench;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal sealed class ClaudeFilePicker
{
    private readonly HashSet<string> _attachments = new(StringComparer.OrdinalIgnoreCase);

    // WebView2 raises WebMessageReceived on the owning STA thread.
    internal JToken Pick(JObject args, bool multiple)
    {
        var all = ClaudeLanguage.T("allFiles") + "|*.*";
        var dialog = new OpenFileDialog
        {
            Multiselect = multiple,
            CheckFileExists = true,
            Title = (string?)args["pickerTitle"] ?? ClaudeLanguage.T(multiple ? "selectFiles" : "selectFile"),
            Filter = (bool?)args["imagesOnly"] == true
                ? ClaudeLanguage.T("images") + "|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp|" + all
                : all
        };
        var files = dialog.ShowDialog() == true ? dialog.FileNames.Select(Attach).ToArray() : Array.Empty<JObject>();
        return multiple
            ? new JObject { ["files"] = new JArray(files) }
            : new JObject { ["file"] = files.FirstOrDefault() };
    }

    internal JObject Attach(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _attachments.Add(fullPath);
        return new JObject { ["label"] = Path.GetFileName(fullPath), ["path"] = fullPath, ["fsPath"] = fullPath };
    }

    internal async Task<JToken> ReadBinaryAsync(JObject args)
    {
        var path = GetAttachment(args);
        var bytes = await Task.Run(() => ReadFile(path));
        var data = Convert.ToBase64String(bytes);
        return new JObject { ["contentsBase64"] = data, ["data"] = data };
    }

    internal async Task<JToken> PreviewImageAsync(JObject args)
    {
        var path = GetAttachment(args);
        return await Task.Run(() => ClaudeAttachmentImage.Read(path));
    }

    internal async Task PrepareAttachmentsAsync(JObject args)
    {
        var data = new JArray();
        if (args["input"] is JArray input)
        {
            foreach (var item in input.OfType<JObject>())
            {
                if ((string?)item["type"] == "localImage")
                    data.Add(await PreviewImageAsync(item));
                else if ((string?)item["type"] == "image")
                    data.Add(item.DeepClone());
            }
        }

        if (args["attachments"] is JArray files)
        {
            foreach (var file in files.OfType<JObject>())
            {
                var path = (string?)file["fsPath"] ?? (string?)file["path"];
                if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                var selected = GetAttachment(new JObject { ["path"] = path });
                var bytes = await Task.Run(() => ReadFile(selected, 20 * 1024 * 1024));
                if (bytes.Length < 5 || System.Text.Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-")
                    throw new InvalidDataException(ClaudeLanguage.T("invalidPdf"));
                data.Add(new JObject
                {
                    ["type"] = "document", ["title"] = Path.GetFileName(selected),
                    ["url"] = "data:application/pdf;base64," + Convert.ToBase64String(bytes)
                });
            }
        }

        // Only the worker request carries the document bytes, never the saved chat.
        args["attachmentData"] = data;
    }

    private string GetAttachment(JObject args)
    {
        var path = ResolvePath((string?)args["path"] ?? (string?)args["uri"]);
        if (!_attachments.Contains(path)) throw new InvalidOperationException(ClaudeLanguage.T("selectFile"));
        return path;
    }

    internal static byte[] ReadFile(string path, int maxBytes = 50 * 1024 * 1024)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > maxBytes) throw new InvalidDataException(ClaudeLanguage.T("attachmentTooLarge"));
        using var reader = new BinaryReader(stream);
        var data = reader.ReadBytes((int)stream.Length);
        if (data.Length != stream.Length) throw new IOException(ClaudeLanguage.T("attachmentChanged"));
        return data;
    }

    internal static JObject Metadata(JObject args)
    {
        var path = ResolvePath((string?)args["path"] ?? (string?)args["uri"]);
        var info = new FileInfo(path);
        if (!info.Exists) return new JObject { ["isFile"] = false };
        return new JObject
        {
            ["isFile"] = true, ["size"] = info.Length, ["sizeBytes"] = info.Length,
            ["mtimeMs"] = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds()
        };
    }

    private static string ResolvePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException(ClaudeLanguage.T("selectFile"));
        if (path!.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
            path = uri.LocalPath;
        if (path.Length >= 4 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':')
            path = path.Substring(1);
        return Path.GetFullPath(path);
    }
}

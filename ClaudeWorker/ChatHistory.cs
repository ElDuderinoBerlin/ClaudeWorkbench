using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

// One file per chat. Several windows and workers share the folder, so a change is applied
// to the stored chat under the mutex. No client ever writes back its own copy of a chat.
internal sealed class ChatHistory
{
    private readonly string _folder;
    private readonly Func<string, bool> _isRunningHere;
    private readonly Action<string> _warn;
    private readonly ChatImages _images;
    private readonly Dictionary<string, (DateTime Written, long Length)> _seen = new(StringComparer.OrdinalIgnoreCase);

    internal JObject Threads { get; } = new();

    internal ChatHistory(string directory, ChatImages images, Func<string, bool> isRunningHere, Action<string> warn)
    {
        _warn = warn;
        _images = images;
        _folder = Path.Combine(directory, "threads");
        _isRunningHere = isRunningHere;
        Directory.CreateDirectory(_folder);
        var previous = Path.Combine(directory, "threads.json");
        try
        {
            if (File.Exists(previous)) Locked(() => Import(previous));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            // Keep the old file and try again with the next connection.
            _warn(ClaudeLanguage.T("historyLoad") + " " + ex.Message);
        }
        Refresh();
    }

    // Earlier versions kept all chats in one file. Keep it as a backup after the import.
    private void Import(string previous)
    {
        if (!File.Exists(previous) || TryRead(previous) is not { } chats) return;
        foreach (var chat in chats.Properties())
        {
            if (chat.Value is not JObject thread || !Guid.TryParse(chat.Name, out _)) continue;
            thread["id"] ??= chat.Name;
            _images.Store(thread);
            if (!File.Exists(FileFor(chat.Name))) Write(FileFor(chat.Name), thread);
        }
        File.Move(previous, previous + ".migrated", true);
    }

    private string FileFor(string id) => Path.Combine(_folder, id + ".json");

    // Picks up chats and turns that other windows have stored since the last request.
    internal void Refresh()
    {
        var changed = new DirectoryInfo(_folder).EnumerateFiles("*.json")
            .Where(file => !_seen.TryGetValue(file.Name, out var known) || known != (file.LastWriteTimeUtc, file.Length))
            .ToArray();
        if (changed.Length == 0) return;
        try
        {
            Locked(() =>
            {
                foreach (var file in changed)
                {
                    try
                    {
                        if (!file.Exists || TryRead(file.FullName) is not { } stored) continue;
                        stored["id"] ??= Path.GetFileNameWithoutExtension(file.Name);
                        Merge(stored);
                        Remember(file.FullName);
                    }
                    // Another program holds this file. The next request reads it again.
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            });
        }
        catch (TimeoutException) { }
    }

    // A damaged file costs one chat at most. Set it aside so that it can still be repaired by hand.
    private JObject? TryRead(string file)
    {
        try { return Read(file); }
        catch (JsonException)
        {
            var damaged = $"{file}.damaged-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
            File.Move(file, damaged);
            _warn(ClaudeLanguage.T("historyDamaged") + "\n" + damaged);
            return null;
        }
    }

    internal void Update(JObject thread, Action<JObject> change)
    {
        var file = FileFor((string)thread["id"]!);
        Locked(() =>
        {
            var stored = (File.Exists(file) ? TryRead(file) : null) ?? (JObject)thread.DeepClone();
            change(stored);
            Write(file, stored);
            Merge(stored);
            Remember(file);
        });
    }

    // Adds or replaces the given turn. Finished turns that could not be stored earlier follow as well.
    internal static void PutTurn(JObject stored, JObject thread, JObject turn)
    {
        var turns = Turns(stored);
        var unsaved = Turns(thread).OfType<JObject>().Where(item => item != turn &&
            (string?)item["status"] != "inProgress" && Find(turns, (string?)item["id"]) == null);
        foreach (var item in unsaved.Append(turn).ToArray())
        {
            if (Find(turns, (string?)item["id"]) is { } old)
            {
                old.Replace(item.DeepClone());
                continue;
            }
            var next = turns.TakeWhile(other => ((long?)other["startedAt"] ?? 0) <= ((long?)item["startedAt"] ?? 0)).Count();
            turns.Insert(next, item.DeepClone());
        }
    }

    private void Merge(JObject stored)
    {
        var id = (string?)stored["id"];
        if (id == null) return;
        if (Threads[id] is not JObject thread)
        {
            Turns(stored);
            Threads[id] = stored;
            return;
        }

        foreach (var property in stored.Properties().Where(property => property.Name != "turns"))
            thread[property.Name] = property.Value.DeepClone();
        // A running turn keeps its object, because the engine is still changing it.
        var turns = Turns(thread);
        var here = turns.OfType<JObject>().ToArray();
        var merged = new List<JToken>();
        foreach (var turn in Turns(stored).OfType<JObject>())
        {
            var own = here.FirstOrDefault(item => (string?)item["id"] == (string?)turn["id"]);
            merged.Add(own != null && _isRunningHere((string?)own["id"] ?? "") ? own : turn.DeepClone());
        }
        merged.AddRange(here.Where(item => Find(Turns(stored), (string?)item["id"]) == null));
        turns.Clear();
        foreach (var turn in merged) turns.Add(turn);
    }

    private static JArray Turns(JObject thread)
    {
        if (thread["turns"] is JArray turns) return turns;
        turns = new JArray();
        thread["turns"] = turns;
        return turns;
    }

    private static JObject? Find(JArray turns, string? id) =>
        turns.OfType<JObject>().FirstOrDefault(turn => (string?)turn["id"] == id);

    private void Remember(string file)
    {
        var info = new FileInfo(file);
        _seen[info.Name] = (info.LastWriteTimeUtc, info.Length);
    }

    private static JObject Read(string file)
    {
        // Message text that looks like a date must stay text.
        using var reader = new JsonTextReader(new StringReader(File.ReadAllText(file))) { DateParseHandling = DateParseHandling.None };
        var stored = JObject.Load(reader);
        foreach (var turn in (stored["turns"] as JArray ?? new JArray()).OfType<JObject>())
        {
            if ((string?)turn["status"] != "inProgress" || TurnOwner.IsAlive((string?)turn["owner"])) continue;
            turn["status"] = "interrupted";
            turn.Remove("owner");
        }
        return stored;
    }

    private static void Write(string file, JObject thread)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, thread.ToString(Formatting.None));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temporary, file, true);
                    return;
                }
                // Virus scanners and backup tools can hold the file for a moment.
                catch (Exception ex) when (attempt < 5 && ex is (IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(50 * attempt);
                }
            }
        }
        finally { File.Delete(temporary); }
    }

    private static void Locked(Action action)
    {
        using var mutex = new Mutex(false, @"Local\ClaudeVsix.Threads");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException(ClaudeLanguage.T("historyBusy"));
        }
        catch (AbandonedMutexException) { }
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }
}

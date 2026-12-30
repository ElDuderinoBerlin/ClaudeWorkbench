using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

// One file per chat. Several windows and workers share the folder, so a change is applied
// to the stored chat under the mutex. No client ever writes back its own copy of a chat.
internal sealed class ChatHistory
{
    private readonly string _folder;
    private readonly Func<string, bool> _isRunningHere;
    private readonly Dictionary<string, (DateTime Written, long Length)> _seen = new(StringComparer.OrdinalIgnoreCase);

    internal JObject Threads { get; } = new();

    internal ChatHistory(string directory, Func<string, bool> isRunningHere)
    {
        _folder = Path.Combine(directory, "threads");
        _isRunningHere = isRunningHere;
        Directory.CreateDirectory(_folder);
        var previous = Path.Combine(directory, "threads.json");
        if (File.Exists(previous)) Locked(() => Import(previous));
        Refresh();
    }

    // Earlier versions kept all chats in one file. Keep it as a backup after the import.
    private void Import(string previous)
    {
        if (!File.Exists(previous)) return;
        foreach (var chat in Read(previous).Properties())
        {
            if (chat.Value is not JObject thread || !Guid.TryParse(chat.Name, out _)) continue;
            thread["id"] ??= chat.Name;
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
        Locked(() =>
        {
            foreach (var file in changed)
            {
                Merge(Read(file.FullName));
                Remember(file.FullName);
            }
        });
    }

    internal void Update(JObject thread, Action<JObject> change)
    {
        var file = FileFor((string)thread["id"]!);
        Locked(() =>
        {
            var stored = File.Exists(file) ? Read(file) : (JObject)thread.DeepClone();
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
        return JObject.Load(reader);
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

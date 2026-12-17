using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;

namespace Cbubble.Services;

/// <summary>A live Claude Code session (one entry of ~/.claude/sessions).</summary>
public sealed class SessionInfo
{
    public string SessionId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Cwd { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTime UpdatedAt { get; init; }
    public string? Transcript { get; init; }
    /// <summary>Where the session runs: "claude-desktop" for the app, else a terminal / CLI.</summary>
    public string Entrypoint { get; init; } = "";
    public bool Busy => Status == "busy";
    public bool IsSelected { get; set; }

    public Brush Dot => Busy ? Ui.Green : Ui.Grey;
    public Brush ChipBrush => IsSelected ? Ui.Selected : Ui.Chip;
}

/// <summary>The session's main agent or one of its subagents.</summary>
public sealed class AgentInfo
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Model { get; init; } = "";
    public string State { get; init; } = "";
    public bool Running { get; init; }
    public bool IsMain { get; init; }
    public DateTime LastActivity { get; init; }
    public string Path { get; init; } = "";

    public Brush Dot => Running ? Ui.Green : Ui.Grey;
    public Brush StateBrush => Running ? Ui.Green : Ui.Soft;
    /// <summary>How many times this agent was launched in the session (the row shows the latest).</summary>
    public int Runs { get; set; } = 1;
    public string Meta => string.Join(" · ",
        new[] { Model, Runs > 1 ? $"{Runs} runs" : "", Ui.Ago(LastActivity) }.Where(s => s.Length > 0));
    public string Signature => $"{Id}|{State}|{Runs}|{LastActivity.Ticks}";
}

public sealed class FeedItem
{
    public DateTime Time { get; init; }
    public string Kind { get; init; } = "";
    public string Text { get; init; } = "";
    public bool Mono { get; init; }
    public Brush KindBrush { get; init; } = Ui.Soft;
    /// <summary>Start of a new exchange (a user prompt after earlier activity): draws a separator.</summary>
    public bool Divider { get; set; }
    public System.Windows.Visibility DividerVis => Divider ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string TimeText => Time.ToString("HH:mm:ss");
    public FontFamily Face => Mono ? MonoFace : TextFace;

    private static readonly FontFamily MonoFace = new("Cascadia Mono, Consolas");
    private static readonly FontFamily TextFace = new("Segoe UI Variable Text, Segoe UI");
}

public sealed class TokenStats
{
    public long Messages, Input, Output, CacheRead, CacheWrite;
}

/// <summary>
/// Reads what Claude Code already writes to disk: the live-session registry (~/.claude/sessions),
/// each session's transcript and its subagents' transcripts (~/.claude/projects). Read-only.
/// </summary>
public sealed class SessionService
{
    private readonly Dictionary<string, string?> _transcripts = new();

    private static string ProjectsDir => System.IO.Path.Combine(Paths.ClaudeHome, "projects");

    /// <summary>
    /// The process ids of the Claude Desktop app (its main process and the Electron helpers).
    /// They are named "claude" like the Claude Code CLI's, so they are told apart by where the exe
    /// lives: the Store package (...\WindowsApps\Claude_...) or the classic installer's folder
    /// (...\AnthropicClaude\...). CBUBBLE_DESKTOP_PATH replaces those markers (testing).
    /// </summary>
    private static HashSet<int> DesktopPids()
    {
        var markers = Environment.GetEnvironmentVariable("CBUBBLE_DESKTOP_PATH") is { Length: > 0 } custom
            ? new[] { custom }
            : new[] { @"\WindowsApps\Claude_", @"\AnthropicClaude\" };
        var pids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("claude"))
        {
            try
            {
                // QueryFullProcessImageName (via Cbubble.Native) reads the path at standard-user
                // level and works for Store-packaged installs, unlike process.MainModule.
                var path = Cbubble.Native.ProcessPath(process.Id);
                if (path is not null && markers.Any(m => path.Contains(m, StringComparison.OrdinalIgnoreCase)))
                    pids.Add(process.Id);
            }
            catch
            {
                // A process that just exited.
            }
            finally
            {
                process.Dispose();
            }
        }
        return pids;
    }

    /// <summary>
    /// Does the Claude Desktop app have a window right now? True while one of its processes owns a
    /// real top-level window — open on screen or minimized (both count) — but not when the app is
    /// only in the tray, and not for its stray background helper processes.
    /// </summary>
    public static bool DesktopWindowOpen() => Cbubble.Native.AnyOpenWindow(DesktopPids());

    /// <summary>Is a Claude Code session running outside the desktop app (a terminal / CLI session)?</summary>
    public bool TerminalActive()
    {
        var dir = System.IO.Path.Combine(Paths.ClaudeHome, "sessions");
        if (!Directory.Exists(dir)) return false;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(file));
                var r = doc.RootElement;
                var pid = (int)r.Num("pid");
                if (pid != 0 && Alive(pid) && r.Str("entrypoint") != "claude-desktop") return true;
            }
            catch
            {
            }
        }
        return false;
    }

    /// <summary>
    /// Should the strip be shown? Yes while a Claude Desktop window is open, or a Claude Code
    /// terminal session is running. No for a tray/minimized window or stray background processes.
    /// </summary>
    public bool ClaudePresent() => TerminalActive() || DesktopWindowOpen();

    /// <summary>Is any Claude Code session open? (A registry entry whose process is alive.)</summary>
    public bool AnyOpen()
    {
        var dir = System.IO.Path.Combine(Paths.ClaudeHome, "sessions");
        if (!Directory.Exists(dir)) return false;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(file));
                var pid = (int)doc.RootElement.Num("pid");
                if (pid != 0 && Alive(pid)) return true;
            }
            catch
            {
            }
        }
        return false;
    }

    public List<SessionInfo> GetSessions()
    {
        var list = new List<SessionInfo>();
        var dir = System.IO.Path.Combine(Paths.ClaudeHome, "sessions");
        if (!Directory.Exists(dir)) return list;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(file));
                var r = doc.RootElement;
                var pid = (int)r.Num("pid");
                if (pid == 0 || !Alive(pid)) continue;
                var id = r.Str("sessionId");
                var cwd = r.Str("cwd");
                var name = r.Str("name");
                list.Add(new SessionInfo
                {
                    SessionId = id,
                    Cwd = cwd,
                    Name = name.Length > 0 ? name : System.IO.Path.GetFileName(cwd.TrimEnd('\\', '/')),
                    Status = r.Str("status"),
                    UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(r.Num("statusUpdatedAt"), r.Num("updatedAt"))).LocalDateTime,
                    Entrypoint = r.Str("entrypoint"),
                    Transcript = FindTranscript(id),
                });
            }
            catch
            {
                // A file caught mid-write: it is read again on the next pass.
            }
        }
        return list.OrderByDescending(s => s.Busy).ThenByDescending(s => s.UpdatedAt).ToList();
    }

    public List<AgentInfo> GetAgents(SessionInfo session)
    {
        var agents = new List<AgentInfo>();
        if (session.Transcript is not { } transcript) return agents;

        agents.Add(new AgentInfo
        {
            Id = "main",
            IsMain = true,
            Title = L.T("main_agent"),
            Description = session.Name,
            Running = session.Busy,
            State = session.Busy ? L.T("st_working") : L.T("st_idle"),
            LastActivity = File.Exists(transcript) ? File.GetLastWriteTime(transcript) : session.UpdatedAt,
            Path = transcript,
        });

        var subDir = System.IO.Path.Combine(transcript[..^".jsonl".Length], "subagents");
        if (!Directory.Exists(subDir)) return agents;

        var subs = new List<AgentInfo>();
        foreach (var file in Directory.EnumerateFiles(subDir, "agent-*.jsonl"))
        {
            string type = "", desc = "", model = "";
            var finished = false;
            var meta = file[..^".jsonl".Length] + ".meta.json";
            try
            {
                if (File.Exists(meta))
                {
                    using var doc = JsonDocument.Parse(ReadShared(meta));
                    type = doc.RootElement.Str("agentType");
                    desc = doc.RootElement.Str("description");
                    model = doc.RootElement.Str("model");
                    finished = doc.RootElement.Flag("finished");
                }
            }
            catch
            {
            }
            var last = File.GetLastWriteTime(file);
            // No "finished" mark yet: it's running while its session works or it wrote recently.
            var running = !finished && (session.Busy || DateTime.Now - last < TimeSpan.FromMinutes(2));
            subs.Add(new AgentInfo
            {
                Id = System.IO.Path.GetFileNameWithoutExtension(file),
                Title = type.Length > 0 ? type : "agent",
                Description = desc,
                Model = model.Replace("claude-", ""),
                Running = running,
                State = running ? L.T("st_running") : finished ? L.T("st_done") : L.T("st_stopped"),
                LastActivity = last,
                Path = file,
            });
        }
        // One row per agent (its type), however many times it was launched: the row stands for
        // its latest run (a run still going wins), and that run's discussion is what a click opens.
        var unique = subs
            .GroupBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .Select(runs =>
            {
                var latest = runs.OrderByDescending(a => a.Running).ThenByDescending(a => a.LastActivity).First();
                latest.Runs = runs.Count();
                return latest;
            });
        agents.AddRange(unique.OrderByDescending(a => a.Running).ThenByDescending(a => a.LastActivity));
        return agents;
    }

    /// <summary>The agent's latest steps, oldest first, from the tail of its transcript.</summary>
    public List<FeedItem> GetFeed(string path, int max = 80)
    {
        var items = new List<FeedItem>();
        foreach (var line in TailLines(path, 768 * 1024))
        {
            if (line.Length < 2 || line[0] != '{') continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var type = r.Str("type");
                if (type != "assistant" && type != "user") continue;
                if (r.Flag("isMeta")) continue;
                if (!r.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content)) continue;
                var time = DateTimeOffset.TryParse(r.Str("timestamp"), out var t) ? t.LocalDateTime : DateTime.Now;

                if (content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString() ?? "";
                    if (type == "user" && !text.StartsWith('<'))
                        items.Add(new FeedItem { Time = time, Kind = "Prompt", Text = Clip(text, 600), KindBrush = Ui.Blue });
                    continue;
                }
                if (content.ValueKind != JsonValueKind.Array) continue;

                foreach (var block in content.EnumerateArray())
                {
                    switch (block.Str("type"))
                    {
                        case "text":
                            var say = block.Str("text").Trim();
                            if (say.Length == 0 || say.StartsWith("<system-reminder")) break;
                            items.Add(type == "assistant"
                                ? new FeedItem { Time = time, Kind = "Claude", Text = Clip(say, 900), KindBrush = Ui.Coral }
                                : new FeedItem { Time = time, Kind = "Prompt", Text = Clip(say, 600), KindBrush = Ui.Blue });
                            break;
                        case "tool_use":
                            items.Add(new FeedItem
                            {
                                Time = time,
                                Kind = block.Str("name"),
                                Text = Clip(Summarize(block), 400),
                                Mono = true,
                                KindBrush = Ui.Purple,
                            });
                            break;
                        case "tool_result":
                            var error = block.Flag("is_error");
                            var result = ResultText(block).Trim();
                            if (result.Length == 0) break;
                            items.Add(new FeedItem
                            {
                                Time = time,
                                Kind = error ? "Error" : "Result",
                                Text = Clip(result, 320),
                                Mono = true,
                                KindBrush = error ? Ui.Red : Ui.Grey,
                            });
                            break;
                    }
                }
            }
            catch
            {
                // The tail's first line may be cut, the last one half-written.
            }
        }
        // A separator before each new user prompt (a fresh launch within the session).
        for (var i = 1; i < items.Count; i++)
            if (items[i].Kind == "Prompt") items[i].Divider = true;

        return items.Count > max ? items.GetRange(items.Count - max, max) : items;
    }

    private static string Summarize(JsonElement toolUse)
    {
        if (!toolUse.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object) return "";
        foreach (var key in new[] { "command", "file_path", "pattern", "description", "prompt", "query", "url", "skill", "message" })
        {
            var v = input.Str(key);
            if (v.Length > 0) return v;
        }
        var raw = input.GetRawText();
        return raw == "{}" ? "" : raw;
    }

    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var c)) return "";
        if (c.ValueKind == JsonValueKind.String) return c.GetString() ?? "";
        if (c.ValueKind != JsonValueKind.Array) return "";
        var sb = new StringBuilder();
        foreach (var part in c.EnumerateArray())
            if (part.Str("type") == "text") sb.AppendLine(part.Str("text"));
        return sb.ToString();
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + " …";

    // ---- today's tokens, summed from every transcript touched today (incremental) ----

    private readonly Dictionary<string, long> _offsets = new();
    private readonly Dictionary<string, (long In, long Out, long Read, long Write)> _byMessage = new();
    private DateTime _day = DateTime.Today;
    private readonly object _statsLock = new();

    public TokenStats GetTodayStats()
    {
        lock (_statsLock)
        {
            if (_day != DateTime.Today)
            {
                _day = DateTime.Today;
                _offsets.Clear();
                _byMessage.Clear();
            }
            if (Directory.Exists(ProjectsDir))
            {
                foreach (var file in Directory.EnumerateFiles(ProjectsDir, "*.jsonl", SearchOption.AllDirectories))
                {
                    try
                    {
                        if (File.GetLastWriteTime(file) < _day) continue;
                        ScanUsage(file);
                    }
                    catch
                    {
                    }
                }
            }
            var stats = new TokenStats { Messages = _byMessage.Count };
            foreach (var u in _byMessage.Values)
            {
                stats.Input += u.In;
                stats.Output += u.Out;
                stats.CacheRead += u.Read;
                stats.CacheWrite += u.Write;
            }
            return stats;
        }
    }

    private void ScanUsage(string file)
    {
        _offsets.TryGetValue(file, out var offset);
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < offset) offset = 0;
        if (fs.Length == offset) return;
        fs.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[fs.Length - offset];
        var read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var end = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
        if (end < 0) return;
        _offsets[file] = offset + end + 1;

        foreach (var line in Encoding.UTF8.GetString(buffer, 0, end).Split('\n'))
        {
            if (!line.Contains("\"usage\"") || !line.Contains("\"assistant\"")) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.Str("type") != "assistant") continue;
                if (!DateTimeOffset.TryParse(r.Str("timestamp"), out var t) || t.LocalDateTime.Date != _day) continue;
                if (!r.TryGetProperty("message", out var msg) || !msg.TryGetProperty("usage", out var u)) continue;
                var id = msg.Str("id");
                if (id.Length == 0) id = r.Str("uuid");
                // A streamed message is written several times; the last write has the final counts.
                _byMessage[id] = (u.Num("input_tokens"), u.Num("output_tokens"),
                    u.Num("cache_read_input_tokens"), u.Num("cache_creation_input_tokens"));
            }
            catch
            {
            }
        }
    }

    // ---- helpers ----

    private string? FindTranscript(string sessionId)
    {
        if (_transcripts.TryGetValue(sessionId, out var known) && known is not null) return known;
        string? found = null;
        if (Directory.Exists(ProjectsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(ProjectsDir))
            {
                var candidate = System.IO.Path.Combine(dir, sessionId + ".jsonl");
                if (File.Exists(candidate))
                {
                    found = candidate;
                    break;
                }
            }
        }
        _transcripts[sessionId] = found;
        return found;
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string[] TailLines(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[fs.Length - start];
            var read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var from = 0;
            if (start > 0)
            {
                from = Array.IndexOf(buffer, (byte)'\n', 0, read) + 1;
                if (from == 0) return Array.Empty<string>();
            }
            return Encoding.UTF8.GetString(buffer, from, read - from).Split('\n');
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}

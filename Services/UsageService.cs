using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Windows.Media;

namespace Cbubble.Services;

/// <summary>One rate-limit window (the 5-hour session, the week, a per-model week...).</summary>
public sealed record UsageLimit
{
    public string Key { get; init; } = "";
    public string Short { get; init; } = "";
    public string Label { get; init; } = "";
    public double Percent { get; init; }
    public DateTimeOffset? ResetsAt { get; init; }
    /// <summary>When this figure was read, and from where.</summary>
    public DateTime At { get; init; }
    public string Source { get; init; } = "";

    public string PercentText => $"{Math.Round(Percent)}%";

    /// <summary>The per-model weekly limit's model name, when the usage service gives one.</summary>
    public string Model { get; init; } = "";

    /// <summary>The label in the current language (the service sends English).</summary>
    public string DisplayLabel => Key switch
    {
        "five_hour" => L.T("lim_5h"),
        "seven_day" => L.T("lim_7d"),
        "seven_day_opus" => L.T("lim_week", "Opus"),
        "seven_day_sonnet" => L.T("lim_week", "Sonnet"),
        _ when Model.Length > 0 => L.T("lim_week", Model),
        _ => Label,
    };

    /// <summary>"2h", "4d", "35m": the bar's compact countdown.</summary>
    public string ResetShort
    {
        get
        {
            if (ResetsAt is not { } at) return "";
            var left = at - DateTimeOffset.Now;
            if (left <= TimeSpan.Zero) return L.T("t_now");
            if (left.TotalDays >= 1) return $"{(int)Math.Round(left.TotalDays)}d";
            if (left.TotalHours >= 1) return $"{(int)Math.Round(left.TotalHours)}h";
            return $"{Math.Max(1, (int)left.TotalMinutes)}m";
        }
    }

    public string ResetLong
    {
        get
        {
            if (ResetsAt is not { } at) return L.T("no_reset");
            var left = at - DateTimeOffset.Now;
            if (left <= TimeSpan.Zero) return L.T("reset_now");
            var span = left.TotalDays >= 1 ? $"{(int)left.TotalDays}d {left.Hours}h"
                : left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes}m"
                : $"{Math.Max(1, left.Minutes)}m";
            var text = L.T("resets_in", span, at.LocalDateTime.ToString("ddd HH:mm", L.Culture));
            // Said only when this figure is older than the others (the per-model one can lag).
            return DateTime.Now - At > TimeSpan.FromMinutes(3) ? $"{text} · {L.T("as_of", At.ToString("HH:mm"))}" : text;
        }
    }

    public Brush Brush => Ui.Level(Percent);

    /// <summary>Whether this limit is one of those shown in the taskbar widget (set by the card).</summary>
    public bool Selected { get; set; }
    /// <summary>The row's background in the card: tinted when it is shown in the widget.</summary>
    public Brush RowBrush => Selected ? Ui.Selected : System.Windows.Media.Brushes.Transparent;
}

public sealed class UsageSnapshot
{
    public List<UsageLimit> Limits { get; init; } = new();
    public string Plan { get; init; } = "";
    public DateTime? FetchedAt { get; init; }
    public string? Error { get; init; }
    /// <summary>Where the leading figure came from: "status line", "usage service" or "reply headers".</summary>
    public string Source { get; init; } = "";

    public UsageLimit? Find(string key) => Limits.FirstOrDefault(l => l.Key == key);

    /// <summary>The weekly limit of one model (e.g. "This week · Fable"), when the plan has one.</summary>
    public UsageLimit? Scoped => Limits.FirstOrDefault(l => l.Key.StartsWith("weekly_scoped"));
}

/// <summary>
/// The account's rate-limit usage, from three sources merged by freshness:
///  - status line: what Claude Code hands statusline.js, saved to ~/.claude/cbubble-usage.json
///    (terminal sessions only; 5-hour and weekly). No token, no network.
///  - reply headers: a one-token message to the Messages API when a session stops working, whose reply headers
///    state the 5-hour and weekly usage. Works whichever app is in use; costs a few tokens.
///  - usage service: api.anthropic.com/api/oauth/usage on the same trigger but at most every 5 minutes, the only source of the
///    per-model weekly limits. It refuses frequent callers, hence the slower pace.
/// The last two use the access token Claude Code keeps in ~/.claude/.credentials.json: read
/// only, never written or refreshed, and sent only to api.anthropic.com.
/// </summary>
public sealed class UsageService
{
    private const string Endpoint = "https://api.anthropic.com/api/oauth/usage";
    private const string MessagesUrl = "https://api.anthropic.com/v1/messages";
    private static readonly string[] ProbeModels = { "claude-haiku-4-5", "claude-haiku-5-5" };
    /// <summary>The usage service, every 5 minutes: the only source of the per-model weekly limit.</summary>
    private static readonly bool UseService = true;
    /// <summary>The status line file written by terminal sessions. Off: the 30 s probe covers it.</summary>
    private static readonly bool UseStatusLine = false;
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ServiceEvery = TimeSpan.FromMinutes(5);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string LocalFile => Path.Combine(Paths.ClaudeHome, "cbubble-usage.json");
    private static string WaitFile => Path.Combine(AppContext.BaseDirectory, "cbubble.wait");

    private List<UsageLimit> _service = new();
    private List<UsageLimit> _headers = new();
    private string _plan = "";
    private DateTime _lastService = DateTime.MinValue;
    private DateTime _lastProbe = DateTime.MinValue;
    private DateTime _waitUntil = DateTime.MinValue;
    private int _backoffMinutes;
    private bool _headersLogged;
    private bool _servicePending;

    /// <summary>A usage-service call was skipped as too soon after the last one, and may go now.</summary>
    public bool ServiceDue =>
        _servicePending && DateTime.Now >= _waitUntil && DateTime.Now - _lastService >= ServiceEvery;

    public UsageService()
    {
        // A restart keeps honouring a "slow down" the usage service gave the last run.
        try
        {
            if (File.Exists(WaitFile) && long.TryParse(File.ReadAllText(WaitFile), out var ticks))
                _waitUntil = new DateTime(ticks);
        }
        catch
        {
        }
    }

    public async Task<UsageSnapshot> FetchAsync()
    {
        var now = DateTime.Now;
        var local = UseStatusLine ? ReadLocal() : new List<UsageLimit>();
        string? error = null;

        var token = ReadToken(out error);
        if (token is not null)
        {
            try
            {
                if (UseService && now >= _waitUntil && now - _lastService >= ServiceEvery)
                {
                    _lastService = now;
                    _servicePending = false;
                    error = await AskServiceAsync(token);
                }
                else if (UseService)
                {
                    _servicePending = true; // too soon after the last call: ServiceDue says when
                }
                // A terminal session that just reported makes the probe redundant.
                var localFresh = local.Any(l => now - l.At < ProbeEvery);
                if (!localFresh && now - _lastProbe >= ProbeEvery)
                {
                    _lastProbe = now;
                    error = await ProbeAsync(token) ?? error;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                error = "Offline — can't reach Anthropic";
            }
            catch (Exception e)
            {
                error = e.Message;
            }
        }

        // Per limit, the most recent reading wins, whichever source gave it.
        var best = new Dictionary<string, UsageLimit>();
        foreach (var limit in _service.Concat(_headers).Concat(local))
            if (!best.TryGetValue(limit.Key, out var have) || limit.At > have.At) best[limit.Key] = limit;
        var limits = best.Values.Select(Rolled).OrderBy(l => Order(l.Key)).ThenBy(l => l.Label).ToList();
        var lead = limits.FirstOrDefault(l => l.Key == "five_hour") ?? limits.FirstOrDefault();
        return new UsageSnapshot
        {
            Limits = limits,
            Plan = _plan,
            FetchedAt = lead?.At,
            Source = lead?.Source ?? "",
            Error = limits.Count == 0 ? error ?? "No usage data yet" : null,
        };
    }

    /// <summary>A window whose reset time has passed starts again from zero.</summary>
    private static UsageLimit Rolled(UsageLimit limit) =>
        limit.ResetsAt is { } at && at <= DateTimeOffset.Now ? limit with { Percent = 0, ResetsAt = null } : limit;

    /// <summary>
    /// A usable sign-in token. The terminal CLI's (~/.claude/.credentials.json) is preferred while
    /// it is valid; when it is missing or expired, the Claude Desktop app's own token is read so the
    /// figures still show with no terminal session. Both are read-only and used only for usage.
    /// </summary>
    private string? ReadToken(out string? error)
    {
        error = null;
        string? cliToken = null;
        var cliExpired = false;
        try
        {
            var path = Path.Combine(Paths.ClaudeHome, ".credentials.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth))
                {
                    var plan = oauth.Str("subscriptionType");
                    if (plan.Length > 0) _plan = char.ToUpperInvariant(plan[0]) + plan[1..];
                    cliToken = oauth.Str("accessToken");
                    if (cliToken.Length == 0) cliToken = null;
                    cliExpired = oauth.TryGetProperty("expiresAt", out var exp) && exp.ValueKind == JsonValueKind.Number
                                 && DateTimeOffset.FromUnixTimeMilliseconds(exp.GetInt64()) <= DateTimeOffset.Now.AddMinutes(1);
                }
            }
        }
        catch (Exception e)
        {
            error = e.Message;
        }

        if (cliToken is not null && !cliExpired) return cliToken;

        // The desktop app keeps its own token fresh while it runs: prefer it over an expired CLI one.
        try
        {
            if (DesktopToken.Read() is { } desktop)
            {
                if (_plan.Length == 0) _plan = desktop.Plan;
                if (desktop.ExpiresAt is not { } at || at > DateTimeOffset.Now.AddMinutes(1)) return desktop.Token;
                error = "Both the CLI and the Claude Desktop sign-ins have expired";
                return desktop.Token; // expired but worth a try; the call reports 401 if truly dead
            }
        }
        catch (Exception e)
        {
            error ??= e.Message;
        }

        if (cliToken is not null) return cliToken; // expired CLI token as a last resort
        error ??= "Claude isn't signed in on this PC";
        return null;
    }

    /// <summary>The usage service: every limit of the plan. Returns what went wrong, if anything.</summary>
    private async Task<string?> AskServiceAsync(string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        req.Headers.TryAddWithoutValidation("User-Agent", "Cbubble/0.1");
        using var res = await Http.SendAsync(req);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            return "Sign-in expired — use Claude Code once to renew it";
        if ((int)res.StatusCode == 429)
        {
            // Told to slow down: wait as long as asked, or back off 5, 10, 20... up to 60 minutes.
            _backoffMinutes = Math.Min(60, Math.Max(5, _backoffMinutes * 2));
            var wait = res.Headers.RetryAfter?.Delta
                       ?? (res.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.Now : (TimeSpan?)null)
                       ?? TimeSpan.FromMinutes(_backoffMinutes);
            if (wait < TimeSpan.FromMinutes(1)) wait = TimeSpan.FromMinutes(1);
            _waitUntil = DateTime.Now + wait;
            try { File.WriteAllText(WaitFile, _waitUntil.Ticks.ToString()); } catch { }
            App.Log($"usage service: 429, waiting until {_waitUntil:HH:mm}");
            return $"Usage service is rate-limiting requests until {_waitUntil:HH:mm}";
        }
        if (!res.IsSuccessStatusCode) return $"Usage service answered {(int)res.StatusCode}";
        _backoffMinutes = 0;

        using var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = body.RootElement;
        var now = DateTime.Now;
        var limits = new List<UsageLimit>();

        // The newer shape: a "limits" array, where a per-model weekly limit is "weekly_scoped".
        if (root.TryGetProperty("limits", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var kind = entry.Str("kind");
                double percent;
                if (entry.TryGetProperty("percent", out var pc) && pc.ValueKind == JsonValueKind.Number) percent = pc.GetDouble();
                else if (entry.TryGetProperty("utilization", out var ut) && ut.ValueKind == JsonValueKind.Number) percent = ut.GetDouble();
                else continue;
                if (kind.Length == 0) continue;

                var model = "";
                if (entry.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object
                    && scope.TryGetProperty("model", out var m))
                {
                    model = m.Str("display_name");
                    if (model.Length == 0) model = m.Str("id");
                }
                var key = kind switch
                {
                    "session" => "five_hour",
                    "weekly_all" => "seven_day",
                    _ => model.Length > 0 ? $"{kind}_{model.ToLowerInvariant().Replace(' ', '_')}" : kind,
                };
                var (s, label) = Name(key);
                if (model.Length > 0 && kind.StartsWith("weekly")) (s, label) = ("7d", $"This week · {model}");
                DateTimeOffset? reset = DateTimeOffset.TryParse(entry.Str("resets_at"), out var at) ? at : null;
                limits.Add(new UsageLimit { Key = key, Short = s, Label = label, Model = model, Percent = percent, ResetsAt = reset, At = now, Source = "usage service" });
            }
        }

        // The older shape: one object per window ("five_hour", "seven_day", "seven_day_opus"...).
        foreach (var p in root.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object) continue;
            if (!p.Value.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number) continue;
            if (limits.Any(l => l.Key == p.Name)) continue;
            DateTimeOffset? reset = DateTimeOffset.TryParse(p.Value.Str("resets_at"), out var at) ? at : null;
            var (s, label) = Name(p.Name);
            limits.Add(new UsageLimit { Key = p.Name, Short = s, Label = label, Percent = u.GetDouble(), ResetsAt = reset, At = now, Source = "usage service" });
        }

        if (limits.Count == 0) return "Usage service sent no limits";
        _service = limits;
        return null;
    }

    /// <summary>
    /// Sends the smallest possible message (".", one output token, the cheapest model) and reads
    /// the anthropic-ratelimit-unified-* headers of the reply; they are there even on a refusal.
    /// </summary>
    private static Task<HttpResponseMessage> SendProbeAsync(string token, string model)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, MessagesUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        req.Headers.TryAddWithoutValidation("User-Agent", "Cbubble/0.1");
        req.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                model,
                max_tokens = 1,
                messages = new[] { new { role = "user", content = "." } },
            }),
            System.Text.Encoding.UTF8, "application/json");
        return Http.SendAsync(req);
    }

    private static string UsageHeaders(HttpResponseMessage res) =>
        string.Join(" ", res.Headers.Where(h => h.Key.StartsWith("anthropic-ratelimit", StringComparison.OrdinalIgnoreCase))
            .Select(h => $"{h.Key.Replace("anthropic-ratelimit-", "")}={string.Join(",", h.Value)}"));

    private async Task<string?> ProbeAsync(string token)
    {
        var status = 0;
        if (!_headersLogged && Environment.GetEnvironmentVariable("CBUBBLE_DISCOVER") is { Length: > 0 } discover)
        {
            // Diagnostic, once: does a reply from another model carry its own weekly figure?
            using var probe = await SendProbeAsync(token, discover);
            App.Log($"discover {discover} -> {(int)probe.StatusCode}: {UsageHeaders(probe)}");
        }
        foreach (var model in ProbeModels)
        {
            using var res = await SendProbeAsync(token, model);
            status = (int)res.StatusCode;
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return "Sign-in expired — use Claude Code once to renew it";

            var now = DateTime.Now;
            var limits = new List<UsageLimit>();
            foreach (var (key, header) in new[] { ("five_hour", "5h"), ("seven_day", "7d") })
            {
                var used = Header(res, $"anthropic-ratelimit-unified-{header}-utilization");
                var reset = Header(res, $"anthropic-ratelimit-unified-{header}-reset");
                if (used is null && reset is null) continue;
                var (s, label) = Name(key);
                limits.Add(new UsageLimit
                {
                    Key = key,
                    Short = s,
                    Label = label,
                    Percent = (used ?? 0) * 100,
                    ResetsAt = reset is { } at ? DateTimeOffset.FromUnixTimeSeconds((long)at) : null,
                    At = now,
                    Source = "reply headers",
                });
            }
            if (!_headersLogged && limits.Count > 0)
                {
                    // Once per run: which usage headers this account gets (numbers only, no secrets).
                    _headersLogged = true;
                    var seen = new[] { UsageHeaders(res) };
                App.Log($"probe {model} -> {status}: {string.Join(" ", seen)}");
                }
            if (limits.Count > 0)
            {
                _headers = limits;
                return null;
            }
        }
        return $"No usage headers in the reply ({status})";
    }

    private static double? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var values)
        && double.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>What a terminal session's status line last saved (empty when there's no file).</summary>
    private static List<UsageLimit> ReadLocal()
    {
        var limits = new List<UsageLimit>();
        try
        {
            if (!File.Exists(LocalFile)) return limits;
            using var doc = JsonDocument.Parse(File.ReadAllText(LocalFile));
            var root = doc.RootElement;
            if (!root.TryGetProperty("rate_limits", out var windows) || windows.ValueKind != JsonValueKind.Object) return limits;
            var saved = DateTimeOffset.FromUnixTimeMilliseconds(root.Num("saved_at")).LocalDateTime;

            foreach (var p in windows.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                if (!p.Value.TryGetProperty("used_percentage", out var u) || u.ValueKind != JsonValueKind.Number) continue;
                DateTimeOffset? reset = null;
                if (p.Value.TryGetProperty("resets_at", out var r))
                {
                    if (r.ValueKind == JsonValueKind.Number)
                    {
                        var n = r.GetDouble();
                        reset = n < 1e11 ? DateTimeOffset.FromUnixTimeSeconds((long)n) : DateTimeOffset.FromUnixTimeMilliseconds((long)n);
                    }
                    else if (r.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(r.GetString(), out var at))
                    {
                        reset = at;
                    }
                }
                var (s, label) = Name(p.Name);
                limits.Add(new UsageLimit { Key = p.Name, Short = s, Label = label, Percent = u.GetDouble(), ResetsAt = reset, At = saved, Source = "status line" });
            }
        }
        catch
        {
            // Caught mid-replace: the next pass reads it.
        }
        return limits;
    }

    private static int Order(string key) => key switch { "five_hour" => 0, "seven_day" => 1, _ => 2 };

    private static (string Short, string Label) Name(string key) => key switch
    {
        "five_hour" => ("5h", "Current session · 5 hours"),
        "seven_day" => ("7d", "This week · all models"),
        "seven_day_opus" => ("7d", "This week · Opus"),
        "seven_day_sonnet" => ("7d", "This week · Sonnet"),
        "seven_day_oauth_apps" => ("7d", "This week · connected apps"),
        _ => ("", System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(key.Replace('_', ' '))),
    };
}

internal static class Paths
{
    public static string ClaudeHome =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
}

internal static class Ui
{
    public static readonly Brush Coral = Make("#E07B53");
    public static readonly Brush Amber = Make("#F4A301");
    public static readonly Brush Red = Make("#FF6B6B");
    public static readonly Brush Green = Make("#59D499");
    public static readonly Brush Blue = Make("#5DB3FF");
    public static readonly Brush Purple = Make("#A78BFA");
    public static readonly Brush Grey = Make("#6F6A63");
    public static readonly Brush Soft = Make("#9C978F");
    public static readonly Brush Selected = Make("#33E07B53");
    // Mutable (not frozen) so the card's light theme can repaint session chips.
    public static readonly SolidColorBrush Chip = new((Color)ColorConverter.ConvertFromString("#272729"));
    public static void SetChip(bool light) =>
        Chip.Color = (Color)ColorConverter.ConvertFromString(light ? "#E7E0D2" : "#272729");

    public static Brush Level(double percent) => percent >= 90 ? Red : percent >= 75 ? Amber : Coral;

    public static Brush Make(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 10) return "just now";
        if (d.TotalMinutes < 1) return $"{(int)d.TotalSeconds}s ago";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}m ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h ago";
        return $"{(int)d.TotalDays}d ago";
    }

    public static string Tokens(long n) =>
        n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 1_000 ? $"{n / 1_000.0:0.#}k" : n.ToString();
}

internal static class JsonExt
{
    public static string Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    public static long Num(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt64(out var n) ? n : 0;

    public static bool Flag(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

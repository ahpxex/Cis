using System.Globalization;
using System.Text.Json;
using Cis.Automate;
using Cis.UI.Automation;

// Drives a Cis app's windows through its automation server.
//
//   cis-automate [--app NAME | --socket PATH] [--wait SECONDS] COMMAND [NAME=VALUE ...]
//   cis-automate [--app NAME | --socket PATH] [--wait SECONDS] --script FILE [--keep-going]
//   cis-automate launch [--app NAME] [--wait SECONDS] -- PROGRAM [ARGUMENTS ...]
//   cis-automate stop --app NAME
//   cis-automate apps
//
// The app serves automation when it allows it (DesktopOptions.AllowAutomation) and CIS_AUTOMATION names a socket in a
// folder only you can open. launch does that for you: it starts the program with CIS_AUTOMATION set to a socket in a
// private folder ($TMPDIR/cis-<user>/launched/NAME; %TEMP%\cis-<user>\launched\NAME on Windows, where the "socket"
// is the file naming its pipe), apart from this process and its output in a log there, and waits
// up to --wait seconds (120) for a window; when the app exits first it prints the end of the log. NAME is the
// project's or assembly's (Cis.Gallery) unless --app gives one; launching a name that runs stops it first. stop closes
// the app's windows (its own way out) and kills it, with what it started, only if that doesn't end it. apps lists them.
//
//   cis-automate launch -- dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll
//   cis-automate --app Cis.Gallery tree
//   cis-automate launch --wait 300 -- dotnet watch run --project samples/Cis.Todo --non-interactive -- --sample
//   cis-automate stop --app Cis.Todo
//
// The socket is --socket, else that of the app --app names (launched, or a development build serving in
// $TMPDIR/cis-<user>, as apps lists), else CIS_AUTOMATION. A command's arguments are NAME=VALUE pairs (quote values with spaces); a
// name with a dot sets a field of an object (from.label=Books to.x=40). The commands are listed in
// src/Cis.UI/Automation/AutomationCommands.cs; some examples:
//
//   windows                                 tree                         layout          audit
//   click label=Save role=Button            click x=40 y=120 count=2     move label=Books
//   press key=Shortcut+N                    type "text=Buy milk"         scroll label=Books dy=600
//   drag from.label=Volume to.x=300 to.y=80 perform label=Volume action=Increment
//   perform label=Volume action=SetValue to=40  perform label=Name action=SetValue "to=Ada Lovelace"
//   wait label=Saved timeout=5              wait label=Loading gone=true
//   wait label=Name value="Ada Lovelace"    wait label=Volume value=40   wait label=Notify checked=true
//   click label=Autumn: match=prefix       click label=Title role=TextField value="Buy milk"
//   click label=Close role=Button inside.label=Tip inside.role=Group (the one inside the tip, when the window has others)
//   screenshot path=/tmp/window.png         resize width=800 height=600  close
//   elements depth=2 (the element tree as JSON, with ids)              element element=12 (one in detail)
//   element x=40 y=120 (what is drawn there)  click element=12
//   frames (why the window keeps asking for frames, when settle doesn't)
//   highlight element=12 (its content, padding and margin over the window)   highlight clear=true   flash on=true
//   pick timeout=60 (waits for a click in the window, and prints what was clicked)   pick cancel=true
//   screenshot path=/tmp/w.png overlay=true
//
// events prints the events the app sends, one JSON object a line, after subscribing to them (frames, tree, focus,
// windows, reload, process, console, stopping, or all; default tree, focus, windows and reload): until the event named by until= comes, or count= of them, or for
// timeout= seconds, or until interrupted. It exits 1 if until= doesn't come in time. With until=reload, after=N waits
// for a hot reload after the Nth (windows says how many there were), so one that comes before the subscription counts.
//
//   events                                  events kinds=frames timeout=2    events kinds=tree until=tree timeout=30
//   events until=reload after=0 timeout=60  (save a change under dotnet watch, then wait for the app to rebuild)
//   events kinds=process count=5            (CPU, memory, GC, threads, UI thread wait, each window's frames, once a second)
//   events kinds=console                    (what the app writes to its console, the lines before first)
//
// A script has one command a line, written the same way (AutomationScript): '#' starts a comment, and ${NAME} outside
// '…' is the environment variable NAME, so a script can write its screenshots where it's told. It stops at the first
// command that fails; with --keep-going it runs on to the end and lists every failure there (to see all a change broke
// in one run, not one per run: later failures may follow from an earlier one). The reply's text is printed (the JSON
// reply when it has none); a failure goes to stderr and the exit code is 1. The socket is waited for up to --wait
// seconds (30), so the app may still be starting.

string? socket = null;
string? app = null;
TimeSpan? waitGiven = null;
string? script = null;
var keepGoing = false;
var rest = new List<string>();
var program = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--socket" when i + 1 < args.Length:
            socket = args[++i];
            break;
        case "--app" when i + 1 < args.Length:
            app = args[++i];
            break;
        case "--wait" when i + 1 < args.Length:
            waitGiven = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture));
            break;
        case "--":
            // What follows is the program to launch, its options its own.
            program.AddRange(args.Skip(i + 1));
            i = args.Length;
            break;
        case "--script" when i + 1 < args.Length:
            script = args[++i];
            break;
        case "--keep-going":
            keepGoing = true;
            break;
        case "-h" or "--help":
            Console.WriteLine("cis-automate [--app NAME | --socket PATH] [--wait SECONDS] COMMAND [NAME=VALUE ...] | --script FILE [--keep-going]\n" +
                "cis-automate launch [--app NAME] [--wait SECONDS] -- PROGRAM [ARGUMENTS ...] | stop --app NAME | apps   (see tools/Cis.Automate/Program.cs)");
            return 0;
        default:
            rest.Add(args[i]);
            break;
    }
}
var launcher = new Launcher(Launcher.DefaultRoot, Console.Out, Console.Error);
switch (rest.FirstOrDefault())
{
    case "launch":
        return await launcher.LaunchAsync(app, waitGiven ?? TimeSpan.FromSeconds(120), program);
    case "stop" when app is not null:
        return await launcher.StopAsync(app);
    case "stop":
        Console.Error.WriteLine("cis-automate: say which app to stop: stop --app NAME (apps lists them).");
        return 2;
    case "apps":
        return launcher.List();
}
if (program.Count > 0)
{
    Console.Error.WriteLine("cis-automate: a program after \"--\" is for launch only.");
    return 2;
}
var wait = waitGiven ?? TimeSpan.FromSeconds(30);
if (socket is null && app is not null)
{
    try
    {
        socket = launcher.SocketOf(app) ?? Launcher.DevelopmentSockets().Where(d => d.Name == app).Select(d => d.Socket).FirstOrDefault();
    }
    catch (IOException e)
    {
        Console.Error.WriteLine($"cis-automate: {e.Message}");
        return 2;
    }
    if (socket is null)
    {
        Console.Error.WriteLine($"cis-automate: no app \"{app}\" was launched, and no development build serves as it. What there is:");
        launcher.List();
        return 2;
    }
}
socket ??= Environment.GetEnvironmentVariable("CIS_AUTOMATION");
if (string.IsNullOrEmpty(socket))
{
    Console.Error.WriteLine("cis-automate: no socket: pass --app NAME (launch starts one) or --socket PATH, or set CIS_AUTOMATION.");
    return 2;
}

List<(int Line, IReadOnlyList<string> Words, string Request)> commands;
try
{
    if (script is null)
    {
        if (rest.Count == 0) throw new FormatException("name a command (windows, tree, click…), or --script FILE.");
        commands = [(0, rest, AutomationScript.Request(rest))];
    }
    else
    {
        commands = AutomationScript.Parse(File.ReadAllText(script), Environment.GetEnvironmentVariable)
            .Select(s => (s.Line, s.Words, s.Request))
            .ToList();
    }
}
catch (Exception ex) when (ex is FormatException or IOException)
{
    Console.Error.WriteLine(script is null ? $"cis-automate: {ex.Message}" : $"cis-automate: {script}: {ex.Message}");
    return 2;
}

if (script is null && rest[0] == "events") return await Events(socket, wait, rest);

using var client = await Connect(socket, wait);
if (client is null) return 2;
var failures = new List<string>();
foreach (var (line, words, request) in commands)
{
    if (script is not null) Console.WriteLine($"> {string.Join(' ', words)}");
    AutomationReply reply;
    try
    {
        reply = await client.SendAsync(request);
    }
    catch (IOException ex)
    {
        Console.Error.WriteLine($"cis-automate: {ex.Message}");
        return 1;
    }
    if (!reply.Ok)
    {
        Console.Error.WriteLine(line > 0 ? $"{script}:{line}: {reply.Error}" : reply.Error);
        if (!keepGoing || script is null) return 1;
        // Its first line says what failed; the rest (what the window has) was printed above.
        failures.Add($"{script}:{line}: {string.Join(' ', words)}\n    {(reply.Error ?? "").Split('\n')[0]}");
        continue;
    }
    Console.WriteLine((reply.Text ?? reply.Json).TrimEnd('\n'));
    if (words[0] == "pick" && !IsCancel(request) && await Picked(client, request, PickNumber(reply)) is { } failure)
    {
        Console.Error.WriteLine(line > 0 ? $"{script}:{line}: {failure}" : failure);
        return 1;
    }
    if (reply.Settled == false)
    {
        Console.Error.WriteLine("(the window hasn't settled in the time given: it still asks for frames)");
        if (reply.FrameRequests is { } frames) Console.Error.WriteLine(frames.TrimEnd('\n'));
    }
}
if (failures.Count > 0)
{
    Console.Error.WriteLine($"\n{failures.Count} of {commands.Count} commands failed:");
    foreach (var failure in failures) Console.Error.WriteLine(failure);
    return 1;
}
return 0;

// A pick replies at once and sends what the user clicked as a "pick" event: waits for it for timeout= seconds (60),
// then prints the element's details. Gives up picking when the time runs out. Null when an element was picked.
static async Task<string?> Picked(AutomationClient client, string request, int number)
{
    double seconds;
    using (var json = JsonDocument.Parse(request))
    {
        seconds = json.RootElement.TryGetProperty("timeout", out var given) && given.ValueKind == JsonValueKind.Number ? given.GetDouble() : 60;
    }
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    long? id;
    try
    {
        while (true)
        {
            var received = await client.ReadEventAsync(limit.Token);
            if (received is null) return "cis-automate: the app closed the connection while picking.";
            if (received.Name != "pick") continue;
            using var picked = JsonDocument.Parse(received.Json);
            if (picked.RootElement.GetProperty("pick").GetInt32() != number) continue;
            var element = picked.RootElement.GetProperty("element");
            id = element.ValueKind == JsonValueKind.Number ? element.GetInt64() : null;
            break;
        }
    }
    catch (OperationCanceledException)
    {
        _ = await client.SendAsync(AutomationScript.Request(["pick", "cancel=true"]));
        return $"cis-automate: nothing was picked in {seconds:0.#} s.";
    }
    if (id is null) return "cis-automate: picking ended without an element (Escape, or another pick).";
    var details = await client.SendAsync(AutomationScript.Request(["element", $"element={id.Value.ToString(CultureInfo.InvariantCulture)}"]));
    if (!details.Ok) return details.Error;
    Console.WriteLine((details.Text ?? details.Json).TrimEnd('\n'));
    return null;
}

static int PickNumber(AutomationReply reply)
{
    using var json = JsonDocument.Parse(reply.Json);
    return json.RootElement.GetProperty("pick").GetInt32();
}

static bool IsCancel(string request)
{
    using var json = JsonDocument.Parse(request);
    return json.RootElement.TryGetProperty("cancel", out var cancel) && cancel.ValueKind == JsonValueKind.True;
}

// Connects to the app at the socket; null, having said why, when it can't.
static async Task<AutomationClient?> Connect(string socket, TimeSpan wait)
{
    try
    {
        if (await AutomationClient.ConnectAsync(socket, wait) is { } client) return client;
        Console.Error.WriteLine($"cis-automate: nothing serves automation at {socket} (waited {wait.TotalSeconds:0} s): is the app running, allowing automation, with CIS_AUTOMATION set to this path?");
    }
    catch (UnauthorizedAccessException e)
    {
        Console.Error.WriteLine($"cis-automate: {e.Message}");
    }
    return null;
}

// Subscribes to events and prints them as they come (see the top of this file).
static async Task<int> Events(string socket, TimeSpan wait, List<string> words)
{
    var kinds = "tree,focus,windows,reload";
    string? until = null;
    int? count = null;
    int? after = null;
    TimeSpan? timeout = null;
    foreach (var word in words.Skip(1))
    {
        var equals = word.IndexOf('=', StringComparison.Ordinal);
        var (name, value) = equals > 0 ? (word[..equals], word[(equals + 1)..]) : (word, "");
        switch (name)
        {
            case "kinds":
                kinds = value;
                break;
            case "until":
                until = value;
                break;
            case "count" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0:
                count = n;
                break;
            case "after" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var reloads):
                after = reloads;
                break;
            case "timeout" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0:
                timeout = TimeSpan.FromSeconds(seconds);
                break;
            default:
                Console.Error.WriteLine($"cis-automate: events takes kinds=, until=, after=, count= and timeout=, not '{word}'.");
                return 2;
        }
    }
    using var client = await Connect(socket, wait);
    if (client is null) return 2;
    var subscribed = await client.SendAsync(AutomationScript.Request(["subscribe", $"events={kinds}"]));
    if (!subscribed.Ok)
    {
        Console.Error.WriteLine(subscribed.Error);
        return 1;
    }
    if (after is { } before)
    {
        // Subscribed first, then asked: a reload past the one given came before the subscription, or is still to come.
        if (until != "reload")
        {
            Console.Error.WriteLine("cis-automate: after= goes with until=reload: it is how many reloads there were before the one to wait for.");
            return 2;
        }
        var windows = await client.SendAsync(AutomationScript.Request(["windows"]));
        using var reply = JsonDocument.Parse(windows.Json);
        if (reply.RootElement.TryGetProperty("reloads", out var reloads) && reloads.GetInt32() > before)
        {
            Console.WriteLine($"{{\"reloads\":{reloads.GetInt32()}}}");
            return 0;
        }
    }
    using var stop = timeout is { } limit ? new CancellationTokenSource(limit) : new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };
    var seen = 0;
    try
    {
        while (await client.ReadEventAsync(stop.Token) is { } received)
        {
            if (after is { } past && received.Name == "reload" && ReloadNumber(received) <= past) continue;
            Console.WriteLine(received.Json);
            if (received.Name == until || ++seen == count) return 0;
        }
        Console.Error.WriteLine("cis-automate: the app closed the connection.");
        return 1;
    }
    catch (OperationCanceledException)
    {
        if (until is null) return 0;
        Console.Error.WriteLine($"cis-automate: no \"{until}\" event came in {timeout?.TotalSeconds:0.#} s.");
        return 1;
    }

    static int ReloadNumber(AutomationEvent reload)
    {
        using var json = JsonDocument.Parse(reload.Json);
        return json.RootElement.GetProperty("reloads").GetInt32();
    }
}

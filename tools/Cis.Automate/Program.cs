using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

// Drives a Cis app's windows through its automation server.
//
//   cis-automate [--socket PATH] [--wait SECONDS] COMMAND [NAME=VALUE ...]
//   cis-automate [--socket PATH] [--wait SECONDS] --script FILE
//
// The app serves automation when it allows it (DesktopOptions.AllowAutomation) and CIS_AUTOMATION names a socket in a
// folder only you can open:
//
//   dir=$(mktemp -d); CIS_AUTOMATION=$dir/app dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll &
//   dotnet artifacts/bin/Cis.Automate/release/cis-automate.dll --socket $dir/app tree
//
// The socket is --socket, else CIS_AUTOMATION. A command's arguments are NAME=VALUE pairs (quote values with spaces); a
// name with a dot sets a field of an object (from.label=Books to.x=40). Some examples:
//
//   windows                                 tree                         layout
//   click label=Save role=Button            click x=40 y=120 count=2     move label=Books
//   press key=Shortcut+N                    type "text=Buy milk"         scroll label=Books dy=600
//   drag from.label=Volume to.x=300 to.y=80 perform label=Volume action=Increment
//   wait label=Saved timeout=5              wait label=Loading gone=true
//   screenshot path=/tmp/window.png         resize width=800 height=600  close
//
// A script has one command a line, written the same way; '#' starts a comment. It stops at the first command that
// fails. The reply's text is printed (a command's JSON reply when it has none); a failure goes to stderr and the exit
// code is 1. Waiting for the app: the socket is waited for up to --wait seconds (30), so the app may still be starting.

var socket = Environment.GetEnvironmentVariable("CIS_AUTOMATION");
var wait = TimeSpan.FromSeconds(30);
string? script = null;
var rest = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--socket" when i + 1 < args.Length:
            socket = args[++i];
            break;
        case "--wait" when i + 1 < args.Length:
            wait = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture));
            break;
        case "--script" when i + 1 < args.Length:
            script = args[++i];
            break;
        case "-h" or "--help":
            Console.WriteLine("cis-automate [--socket PATH] [--wait SECONDS] COMMAND [NAME=VALUE ...] | --script FILE   (see tools/Cis.Automate/Program.cs)");
            return 0;
        default:
            rest.Add(args[i]);
            break;
    }
}
if (string.IsNullOrEmpty(socket))
{
    Console.Error.WriteLine("cis-automate: no socket: pass --socket PATH or set CIS_AUTOMATION.");
    return 2;
}

List<(int Line, List<string> Words)> commands;
try
{
    commands = script is null
        ? rest.Count == 0 ? throw new FormatException("name a command (windows, tree, click…), or --script FILE") : [(0, rest)]
        : File.ReadAllLines(script)
            .Select((text, index) => (Line: index + 1, Words: Words(text)))
            .Where(c => c.Words.Count > 0)
            .ToList();
}
catch (Exception ex) when (ex is FormatException or IOException)
{
    Console.Error.WriteLine($"cis-automate: {ex.Message}");
    return 2;
}

using var connection = await Connect(socket, wait);
if (connection is null)
{
    Console.Error.WriteLine($"cis-automate: nothing serves automation at {socket} (waited {wait.TotalSeconds:0} s): is the app running, allowing automation, with CIS_AUTOMATION set to this path?");
    return 2;
}
using var stream = new NetworkStream(connection, ownsSocket: false);
using var reader = new StreamReader(stream, new UTF8Encoding(false));
var id = 0;
foreach (var (line, words) in commands)
{
    byte[] request;
    try
    {
        request = Request(++id, words);
    }
    catch (FormatException ex)
    {
        Console.Error.WriteLine(line > 0 ? $"cis-automate: {script}:{line}: {ex.Message}" : $"cis-automate: {ex.Message}");
        return 2;
    }
    if (script is not null) Console.WriteLine($"> {string.Join(' ', words)}");
    await stream.WriteAsync(request);
    var reply = await reader.ReadLineAsync();
    if (reply is null)
    {
        Console.Error.WriteLine("cis-automate: the app closed the connection (it quit, or failed: see its output).");
        return 1;
    }
    using var json = JsonDocument.Parse(reply);
    var root = json.RootElement;
    if (!root.GetProperty("ok").GetBoolean())
    {
        Console.Error.WriteLine(line > 0 ? $"{script}:{line}: {root.GetProperty("error").GetString()}" : root.GetProperty("error").GetString());
        return 1;
    }
    if (root.TryGetProperty("text", out var text)) Console.WriteLine(text.GetString()!.TrimEnd('\n'));
    else Console.WriteLine(reply);
    if (root.TryGetProperty("settled", out var settled) && !settled.GetBoolean())
        Console.Error.WriteLine("(the window hasn't settled in the time given: it still asks for frames)");
}
return 0;

static async Task<Socket?> Connect(string path, TimeSpan wait)
{
    var clock = Stopwatch.StartNew();
    while (true)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
            return socket;
        }
        catch (SocketException)
        {
            socket.Dispose();
            if (clock.Elapsed >= wait) return null;
            await Task.Delay(200);
        }
    }
}

// The request for a command and its NAME=VALUE arguments: names the server reads as numbers or booleans are sent as
// such, the rest as strings.
static byte[] Request(int id, List<string> words)
{
    var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
    foreach (var word in words.Skip(1))
    {
        var equals = word.IndexOf('=');
        if (equals <= 0) throw new FormatException($"'{word}' isn't NAME=VALUE.");
        var name = word[..equals];
        var value = word[(equals + 1)..];
        var target = fields;
        var path = name.Split('.');
        for (var i = 0; i < path.Length - 1; i++)
        {
            if (!target.TryGetValue(path[i], out var inner)) target[path[i]] = inner = new SortedDictionary<string, object>(StringComparer.Ordinal);
            target = inner as SortedDictionary<string, object> ?? throw new FormatException($"'{path[i]}' is set and has fields too.");
        }
        target[path[^1]] = Value(path[^1], value);
    }
    var buffer = new ArrayBufferWriter<byte>();
    using (var json = new Utf8JsonWriter(buffer))
    {
        json.WriteStartObject();
        json.WriteNumber("id", id);
        json.WriteString("command", words[0]);
        Write(json, fields);
        json.WriteEndObject();
    }
    buffer.Write("\n"u8);
    return buffer.WrittenSpan.ToArray();

    static void Write(Utf8JsonWriter json, SortedDictionary<string, object> fields)
    {
        foreach (var (name, value) in fields)
        {
            switch (value)
            {
                case double number:
                    json.WriteNumber(name, number);
                    break;
                case bool flag:
                    json.WriteBoolean(name, flag);
                    break;
                case SortedDictionary<string, object> inner:
                    json.WriteStartObject(name);
                    Write(json, inner);
                    json.WriteEndObject();
                    break;
                default:
                    json.WriteString(name, (string)value);
                    break;
            }
        }
    }

    static object Value(string name, string value)
    {
        switch (name)
        {
            case "x" or "y" or "dx" or "dy" or "width" or "height" or "count" or "steps" or "timeout" or "settle":
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? number
                    : throw new FormatException($"{name} is a number, not '{value}'.");
            case "window":
                // A window is an index, or else a title.
                return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? (double)index : value;
            case "gone":
                return value switch
                {
                    "true" => true,
                    "false" => false,
                    _ => throw new FormatException($"{name} is true or false, not '{value}'."),
                };
            default:
                return value;
        }
    }
}

// The words of a script line, as a shell splits them: spaces separate, quotes ("…" with \-escapes, '…' as is) keep
// spaces in, '#' outside quotes starts a comment.
static List<string> Words(string line)
{
    var words = new List<string>();
    var word = new StringBuilder();
    var inWord = false;
    for (var i = 0; i < line.Length; i++)
    {
        var c = line[i];
        if (c == '#' && !inWord) break;
        if (char.IsWhiteSpace(c))
        {
            if (inWord) words.Add(word.ToString());
            word.Clear();
            inWord = false;
            continue;
        }
        inWord = true;
        if (c == '\'')
        {
            var end = line.IndexOf('\'', i + 1);
            if (end < 0) throw new FormatException($"unclosed ' in: {line}");
            word.Append(line, i + 1, end - i - 1);
            i = end;
        }
        else if (c == '"')
        {
            for (i++; ; i++)
            {
                if (i >= line.Length) throw new FormatException($"unclosed \" in: {line}");
                if (line[i] == '"') break;
                if (line[i] == '\\' && i + 1 < line.Length) i++;
                word.Append(line[i]);
            }
        }
        else
        {
            word.Append(c);
        }
    }
    if (inWord) words.Add(word.ToString());
    return words;
}

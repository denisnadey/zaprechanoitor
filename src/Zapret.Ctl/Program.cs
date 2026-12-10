using System.Text.Json;
using Zapret.Core.Ipc;

// zapretctl: command-line access to the Zapretoinator service (used by tests and power users).
//   zapretctl status | list
//   zapretctl add <exe> [--no-block] [--kill] [--name <name>]
//   zapretctl block <id|exe> [--kill] | unblock <id|exe> | remove <id|exe>
//   zapretctl allow <id|exe> <seconds> | allowall <seconds> | unblockall | kill <id|exe>
//   zapretctl releasehelper <id|exe> <helperExe>
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: zapretctl status|list|add|block|unblock|remove|allow|allowall|unblockall|kill ...");
    return 2;
}

string? Opt(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
bool Flag(string name) => args.Contains(name);
Request Target(Request r)
{
    var t = args.Length > 1 ? args[1] : throw new ArgumentException("missing target");
    if (t.Contains('\\') || t.Contains('/') || t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) r.Path = t; else r.Id = t;
    return r;
}

Request req = args[0].ToLowerInvariant() switch
{
    "status" => new Request { Cmd = "status" },
    "list" => new Request { Cmd = "list" },
    "add" => new Request { Cmd = "add", Path = args[1], Blocked = !Flag("--no-block"), Kill = Flag("--kill"), Name = Opt("--name") },
    "block" => Target(new Request { Cmd = "set", Blocked = true, Kill = Flag("--kill") }),
    "unblock" => Target(new Request { Cmd = "set", Blocked = false }),
    "remove" => Target(new Request { Cmd = "remove" }),
    "allow" => Target(new Request { Cmd = "allow", Seconds = int.Parse(args[2]) }),
    "allowall" => new Request { Cmd = "allowAll", Seconds = int.Parse(args[1]) },
    "unblockall" => new Request { Cmd = "unblockAll" },
    "kill" => Target(new Request { Cmd = "kill" }),
    "releasehelper" => Target(new Request { Cmd = "releaseHelper", Name = args[2] }),
    _ => throw new ArgumentException("unknown command " + args[0]),
};

var resp = await ServiceClient.SendAsync(req, 20000);
Console.WriteLine(JsonSerializer.Serialize(resp, new JsonSerializerOptions(Wire.Json) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return resp.Ok ? 0 : 1;

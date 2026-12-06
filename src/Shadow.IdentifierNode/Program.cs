using System.Text.Json;
using Shadow.IdentifierNode;

var key = Environment.GetEnvironmentVariable("SHADOW_IDENTIFIER_KEY");
if (string.IsNullOrWhiteSpace(key) || key.Trim().Length < 8)
{
    Console.Error.WriteLine("Set SHADOW_IDENTIFIER_KEY to a passphrase of at least 8 characters.");
    Console.Error.WriteLine("The passphrase is not stored. It only opens identifiers/identifiers.node.");
    return 2;
}

var repo = FindRoot();
var store = IdentifierStore.Open(
    Path.Combine(repo, "identifiers", "identifiers.node"),
    Path.Combine(repo, "identifiers", "catalog.json"),
    key.Trim());

if (args is ["--export", var exportPath])
{
    var picture = store.Picture();
    var destination = Path.GetFullPath(exportPath);
    var folder = Path.GetDirectoryName(destination);
    if (!string.IsNullOrEmpty(folder))
        Directory.CreateDirectory(folder);
    await File.WriteAllTextAsync(destination, JsonSerializer.Serialize(picture, IdentifierStore.Json));
    Console.WriteLine(destination);
    return 0;
}

if (args.Length != 0)
{
    Console.Error.WriteLine("usage: shadow-identifier-node [--export picture.json]");
    return 2;
}

var page = Path.Combine(repo, "src", "Shadow.IdentifierNode", "www", "index.html");
if (!File.Exists(page))
    page = Path.Combine(AppContext.BaseDirectory, "www", "index.html");

var port = 8787;
if (int.TryParse(Environment.GetEnvironmentVariable("SHADOW_IDENTIFIER_PORT"), out var chosen) && chosen is > 0 and < 65536)
    port = chosen;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancel.Cancel();
};

await IdentifierHost.RunAsync(
    store,
    page,
    Path.Combine(repo, "identifiers", "images"),
    port,
    cancel.Token);
return 0;

static string FindRoot()
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "identifiers", "catalog.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
    }

    throw new InvalidOperationException("Run this from the shadow-drone-detector repository. identifiers/catalog.json was not found.");
}

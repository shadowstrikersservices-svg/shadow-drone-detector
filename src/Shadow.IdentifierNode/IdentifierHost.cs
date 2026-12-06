using System.Net;
using System.Text;
using System.Text.Json;

namespace Shadow.IdentifierNode;

public static class IdentifierHost
{
    public static async Task RunAsync(
        IdentifierStore store,
        string pagePath,
        string imagesDirectory,
        int port,
        CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var stop = cancel.Register(() => listener.Stop());
        Console.WriteLine($"identifier node  http://127.0.0.1:{port}/");
        Console.WriteLine("The database on disk is encrypted. This page is the unlocked view.");

        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Dispatch(store, pagePath, imagesDirectory, context);
        }
    }

    private static async Task Dispatch(
        IdentifierStore store,
        string pagePath,
        string imagesDirectory,
        HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var method = context.Request.HttpMethod;
            if (method == "GET" && path is "/" or "/index.html")
            {
                await WriteFile(response, pagePath, "text/html; charset=utf-8");
                return;
            }

            if (method == "GET" && path == "/api/picture")
            {
                await WriteJson(response, store.Picture());
                return;
            }

            if (method == "GET" && path == "/api/identifiers")
            {
                var query = context.Request.QueryString["q"] ?? "";
                var entries = store.Picture().Entries;
                if (query.Trim().Length > 0)
                {
                    entries = entries.Where(entry =>
                        entry.Ssid.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || entry.Bssid.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || entry.Kind.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || entry.Domain.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                await WriteJson(response, entries);
                return;
            }

            if (method == "POST" && path == "/api/identifiers")
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                if (body.Length > 65_536)
                {
                    await WriteText(response, 413, "That identifier is too large.");
                    return;
                }

                var record = JsonSerializer.Deserialize<IdentifierRecord>(body, IdentifierStore.Json);
                if (record is null)
                {
                    await WriteText(response, 400, "Send JSON with ssid, bssid, and strength.");
                    return;
                }

                try
                {
                    store.Add(record, imagesDirectory);
                }
                catch (ArgumentException ex)
                {
                    await WriteText(response, 400, ex.Message);
                    return;
                }

                await WriteJson(response, store.Picture());
                return;
            }

            if (method == "GET" && path.StartsWith("/images/", StringComparison.Ordinal))
            {
                var name = path["/images/".Length..];
                if (name.Length == 0 || name.Contains('/', StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal))
                {
                    await WriteText(response, 404, "No such image.");
                    return;
                }

                var file = Path.GetFullPath(Path.Combine(imagesDirectory, name));
                var root = Path.GetFullPath(imagesDirectory);
                if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(file))
                {
                    await WriteText(response, 404, "No such image.");
                    return;
                }

                var type = Path.GetExtension(file).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    _ => "image/jpeg"
                };
                await WriteFile(response, file, type);
                return;
            }

            await WriteText(response, 404, "Not found.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            try
            {
                if (!response.OutputStream.CanWrite)
                    return;
                await WriteText(response, 500, "The identifier node could not answer that.");
            }
            catch (HttpListenerException)
            {
            }
        }
    }

    private static async Task WriteJson(HttpListenerResponse response, object body, int status = 200)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, IdentifierStore.Json);
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    private static async Task WriteText(HttpListenerResponse response, int status, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    private static async Task WriteFile(HttpListenerResponse response, string path, string contentType)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        response.StatusCode = 200;
        response.ContentType = contentType;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }
}

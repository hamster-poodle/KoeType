using Hamster;
using System.Net;

static void Assert(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

string root = Directory.CreateTempSubdirectory().FullName;
try
{
    string cache = Path.Combine(root, "cache");
    const string file = "windows-updates.json";
    const string feed = """{"HamType":"0.1.0-preview.20","KoeType":"1.0.1-beta.14","Bundle":"KoeType"}""";
    var server = new Server { Body = feed };
    using var http = new HttpClient(server);
    WindowsUpdates App(string name, string version) => new(name, version, root, cache, http);
    var koe = App("KoeType", "1.0.1-beta.9+build");
    var ham = App("HamType", "0.1.0-preview.19");
    var notices = new List<UpdateInfo>();
    Task<bool> Auto(WindowsUpdates app) => app.RefreshAsync(info => { notices.Add(info); return Task.FromResult(true); }, default);
    await Task.WhenAll(Auto(koe), Auto(ham), Auto(App("HamType", "0.1.0-preview.19")));
    Assert(server.Requests == 1 && notices.Count == 2, "one request and one notice per app across simultaneous launches");
    Assert(koe.Available?.ReleasePage == "https://github.com/hamster-poodle/KoeType/releases/tag/v1.0.1-beta.14"
        && ham.Available?.ReleasePage == "https://github.com/hamster-poodle/HamType/releases/tag/v0.1.0-preview.20",
        "standalone pages and numeric comparison");
    Assert(App("KoeType", "1.0.1-beta.14+abcdef").Available == null && App("HamType", "0.1.0-preview.21").Available == null
        && App("HamType", "0.1.0").Available == null, "ignore equal, older and pre-stable builds");
    Assert(ham.SetAutomatic(false) && !App("HamType", "0.1.0-preview.19").Automatic && koe.Automatic,
        "per-app opt-out persists");
    File.SetLastWriteTimeUtc(Path.Combine(cache, file), DateTime.UtcNow.AddDays(-2));
    Assert(!await Auto(ham) && server.Requests == 1 && await ham.CheckAsync() && server.Requests == 2,
        "opt-out prevents automatic requests but allows manual refresh");
    Assert(ham.SetAutomatic(true), "restore automatic checks");
    File.WriteAllText(Path.Combine(root, file), feed.Replace("beta.14", "beta.13"));
    var pair = App("HamType", "0.1.0-preview.20");
    var pairKoe = App("KoeType", "1.0.1-beta.13");
    await pair.RefreshAsync(_ => Task.FromResult(false), default);
    Assert(!File.Exists(Path.Combine(cache, "Bundle.shown")), "unsent notification can be shown by the other app");
    await Task.WhenAll(Auto(pair), Auto(pairKoe));
    Assert(notices.Count == 3 && pair.Available == pairKoe.Available && pair.Available?.ReleasePage == koe.Available?.ReleasePage
        && pair.Available?.Label(true).Contains("セット版") == true, "one notification for a voice-only bundle update");
    server.Body = feed.Replace("preview.20", "preview.21").Replace("\"Bundle\":\"KoeType\"", "\"Bundle\":\"HamType\"");
    File.SetLastWriteTimeUtc(Path.Combine(cache, file), DateTime.UtcNow.AddHours(-25));
    Assert(await Auto(pair) && server.Requests == 3 && notices.Count == 4
        && pair.Available?.ReleasePage == "https://github.com/hamster-poodle/HamType/releases/tag/v0.1.0-preview.21",
        "long-running app checks again and follows the new bundle owner");
    server.Body = feed.Replace("preview.20", "preview.19");
    Assert(await pair.CheckAsync() && pair.Available == null, "never downgrade the other half of a bundle");
    server.Body = feed.Replace("-beta.14", "");
    Assert(await koe.CheckAsync() && koe.Available?.ReleasePage.EndsWith("/v1.0.1") == true, "stable follows beta");
    var last = koe.Available;
    foreach (string bad in new[] { "{}", "bad json", feed.Replace("beta.14", "preview.14"),
        feed.Replace("beta.14", "beta.14/extra"), feed.Replace("KoeType\"", "https://example.org/\"", StringComparison.Ordinal),
        feed.Replace("beta.14", "beta.9999999999999999") })
    {
        server.Body = bad;
        Assert(!await koe.CheckAsync() && koe.Available == last, "invalid feed preserves known release");
    }
    server.Body = null;
    File.SetLastWriteTimeUtc(Path.Combine(cache, file), DateTime.UtcNow.AddDays(-2));
    Assert(!await koe.CheckAsync() && koe.Available == last, "offline manual check fails without changing cache");
    int requests = server.Requests;
    Assert(!await Auto(koe) && server.Requests == requests, "offline relaunches are throttled");
    using var stop = new CancellationTokenSource();
    var watcher = koe.WatchAsync(_ => throw new Exception("unexpected notice"), stop.Token);
    stop.Cancel();
    await watcher;
    Assert(server.Requests == requests, "shutdown before startup check");
}
finally { Directory.Delete(root, true); }

sealed class Server : HttpMessageHandler
{
    public string? Body;
    public int Requests;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Get || request.Content != null || request.Headers.Authorization != null ||
            request.RequestUri?.AbsoluteUri != "https://raw.githubusercontent.com/hamster-poodle/KoeType/main/windows-updates.json")
            throw new Exception("Unexpected request");
        Interlocked.Increment(ref Requests);
        await Task.Delay(30, token);
        if (Body == null) throw new HttpRequestException("offline");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) };
    }
}

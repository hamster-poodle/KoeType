using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// Compiled into both Windows apps. Only public version numbers cross the network.
namespace Hamster;

internal sealed record UpdateInfo(string Product, string Version, string? Companion, string ReleasePage)
{
    static string Display(string version) => version.Replace("-beta.", " Beta ").Replace("-preview.", " Preview ");

    public string Label(bool japanese) => Companion == null
        ? $"{Product} {Display(Version)}"
        : $"{(japanese ? "セット版" : "Bundle")} · HamType {Display(Version)} + KoeType {Display(Companion)}";

    public bool Open()
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(ReleasePage) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}

internal sealed class WindowsUpdates
{
    const string FileName = "windows-updates.json";
    const string Address = "https://raw.githubusercontent.com/hamster-poodle/KoeType/main/" + FileName;
    readonly string app, version, directory, cache, disabled;
    bool? temporaryPreference;
    readonly Manifest? bundle;
    readonly HttpClient http;

    static WindowsUpdates Create()
    {
        var assembly = typeof(WindowsUpdates).Assembly;
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024
        };
        return new WindowsUpdates(assembly.GetName().Name!,
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            AppContext.BaseDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hamster", "Updates"),
            client);
    }

    public static WindowsUpdates Current { get; } = Create();

    internal WindowsUpdates(string app, string version, string install, string directory, HttpClient http)
    {
        this.app = app;
        this.version = version.Split('+')[0];
        this.directory = directory;
        this.http = http;
        cache = Path.Combine(directory, FileName);
        disabled = Path.Combine(directory, app + ".off");
        bundle = Read(Path.Combine(install, FileName));
    }

    public bool Automatic => temporaryPreference ?? !File.Exists(disabled);

    public bool SetAutomatic(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(directory);
            if (enabled) File.Delete(disabled);
            else File.WriteAllText(disabled, "");
            temporaryPreference = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            temporaryPreference = enabled;
            return false;
        }
    }

    sealed record Manifest(string KoeType, string HamType, string Bundle)
    {
        public string For(string product) => product == "KoeType" ? KoeType : HamType;
    }

    // Stable releases sort after all previews of the same X.Y.Z.
    static Version? Parse(string? value, string product)
    {
        if (value == null || value.Length > 64) return null;
        string channel = product == "KoeType" ? "beta" : "preview";
        var m = Regex.Match(value, @"\A([0-9]+\.[0-9]+\.[0-9]+)(?:-" + channel + @"\.([0-9]+))?\z");
        if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var core)) return null;
        int revision = int.MaxValue;
        if (m.Groups[2].Success && (!int.TryParse(m.Groups[2].Value, out revision) || revision == int.MaxValue)) return null;
        return new Version(core.Major, core.Minor, core.Build, revision);
    }

    static Manifest? Decode(string json)
    {
        var item = JsonSerializer.Deserialize<Manifest>(json);
        return item?.Bundle is "KoeType" or "HamType" && Parse(item.HamType, "HamType") != null
            && Parse(item.KoeType, "KoeType") != null ? item : null;
    }

    static Manifest? Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1024) return null;
            return Decode(File.ReadAllText(path));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public UpdateInfo? Available
    {
        get
        {
            var latest = Read(cache);
            var current = Parse(version, app);
            if (latest == null || current == null || app is not ("HamType" or "KoeType")) return null;
            var next = Parse(latest.For(app), app)!;
            const string root = "https://github.com/hamster-poodle/";
            if (bundle == null || bundle.For(app) != version)
                return next > current ? new(app, latest.For(app), null, $"{root}{app}/releases/tag/v{latest.For(app)}") : null;

            string other = app == "HamType" ? "KoeType" : "HamType";
            var companion = Parse(latest.For(other), other)!;
            var included = Parse(bundle.For(other), other)!;
            if (next < current || companion < included || (next == current && companion == included)) return null;
            string owner = latest.Bundle;
            return new("Bundle", latest.HamType, latest.KoeType, $"{root}{owner}/releases/tag/v{latest.For(owner)}");
        }
    }

    public Task<bool> CheckAsync() => RefreshAsync(null, CancellationToken.None);

    public async Task WatchAsync(Func<UpdateInfo, Task<bool>> notify, CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), stop).ConfigureAwait(false);
            do
            {
                await RefreshAsync(notify, stop).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(1), stop).ConfigureAwait(false);
            } while (!stop.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static bool Recent(string path, TimeSpan interval)
    {
        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
        return age >= TimeSpan.Zero && age < interval;
    }

    internal async Task<bool> RefreshAsync(Func<UpdateInfo, Task<bool>>? notify, CancellationToken stop)
    {
        bool automatic = notify != null;
        if (automatic && !Automatic) return false;
        try
        {
            Directory.CreateDirectory(directory);
            // The IME broker, editor and tray may all start at once. Recheck the cache under one user lock.
            string gate = Path.Combine(directory, "check.lock");
            using var lease = await AcquireAsync(gate, stop).ConfigureAwait(false);
            if (automatic && !Automatic) return false;
            if (!automatic || !Recent(cache, TimeSpan.FromDays(1)) || Read(cache) == null)
            {
                string failed = Path.Combine(directory, "failed");
                if (automatic && Recent(failed, TimeSpan.FromHours(1))) return false;
                File.WriteAllText(failed, "");
                string json = Encoding.UTF8.GetString(await http.GetByteArrayAsync(Address, stop).ConfigureAwait(false));
                if (Decode(json) == null) return false;
                File.WriteAllText(cache + ".tmp", json);
                File.Move(cache + ".tmp", cache, true);
                File.Delete(failed);
            }
            if (notify != null && !stop.IsCancellationRequested && Automatic && Available is { } update)
            {
                string shown = Path.Combine(directory, update.Product + ".shown");
                if (!File.Exists(shown) || File.ReadAllText(shown) != update.ReleasePage)
                {
                    if (await notify(update).WaitAsync(stop).ConfigureAwait(false))
                        File.WriteAllText(shown, update.ReleasePage);
                }
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or HttpRequestException or OperationCanceledException) { return false; }
    }

    static async Task<FileStream> AcquireAsync(string path, CancellationToken stop)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException e) when ((e.HResult & 0xffff) == 32 && attempt < 44)
            {
                await Task.Delay(250, stop).ConfigureAwait(false);
            }
        }
    }
}

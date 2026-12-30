global using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Porta;

public sealed record Profile(string Id, string Title, string Host, int Port, string User, string? Secret)
{
    public string Endpoint => $"{User}@{Host}" + (Port == 22 ? "" : $" · {Port}");
    public string Initial => string.IsNullOrEmpty(Title) ? "P" : System.Globalization.StringInfo.GetNextTextElement(Title).ToUpperInvariant();
    public string Key => $"[{Host.ToLowerInvariant()}]:{Port}";
    byte[] Entropy => Encoding.UTF8.GetBytes($"Porta|{Id}|{Key}|{User}");

    public Profile WithPassword(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try { return this with { Secret = Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser)) }; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public string Password()
    {
        if (Secret is null) return "";
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Secret), Entropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

public sealed class Settings
{
    public string? Language { get; set; }
    public List<Profile> Profiles { get; set; } = new();
    public Dictionary<string,string> Hosts { get; set; } = new();
    public static string Location => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Porta", "settings.json");

    public static Settings Load(string path)
    {
        if (!File.Exists(path)) return new();
        var data = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(path));
        if (data?.Profiles == null || data.Hosts == null || data.Profiles.Any(p => p == null || string.IsNullOrWhiteSpace(p.Host) || string.IsNullOrWhiteSpace(p.User) || p.Port is <1 or >65535))
            throw new InvalidDataException(T("BadProfile"));
        return data;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { IgnoreReadOnlyProperties = true, WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class KeyCheck(string fingerprint, string algorithm, bool changed) : Exception(
    changed ? T("Mismatch") : T("Unknown"))
{
    public string Fingerprint { get; } = fingerprint;
    public string Algorithm { get; } = algorithm;
    public bool Changed { get; } = changed;
}

public static class Ssh
{
    // Refuse unknown keys before authentication. User confirmation happens outside the SSH timeout.
    public static async Task<SftpClient> Connect(Profile p, string password, string? pinned, CancellationToken token)
    {

        var client = new SftpClient(p.Host, p.Port, p.User, password) {
            OperationTimeout = TimeSpan.FromSeconds(60),
            KeepAliveInterval = TimeSpan.FromSeconds(25),
            BufferSize = 64 * 1024
        };
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(18);
        KeyCheck? rejection = null;
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            string id = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            if (pinned == id) e.CanTrust = true;
            else rejection = new(id, e.HostKeyName, pinned != null);
        };
        try
        {
            await client.ConnectAsync(token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            if (rejection != null) throw rejection;
            throw;
        }
    }

    public static string Explain(Exception ex) => ex switch
    {
        OperationCanceledException => T("Aborted"),
        SshAuthenticationException => T("AuthError"),
        SftpPermissionDeniedException or UnauthorizedAccessException => T("Denied"),
        SftpPathNotFoundException or DirectoryNotFoundException or FileNotFoundException => T("NotFound"),
        SocketException or SshOperationTimeoutException or TimeoutException => T("Unreachable"),
        SshConnectionException => T("Disconnected"),
        _ => ex.Message
    };
}

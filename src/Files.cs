using Renci.SshNet;
using Renci.SshNet.Sftp;
using System.Globalization;

namespace Porta;

public sealed record Entry(string Name, string Path, bool Folder, bool Regular, long Size, DateTime Modified)
{
    public string Extension => Folder ? "" : System.IO.Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
    public string Type => Folder ? T("Folder") : !Regular ? T("Other") : Extension == "" ? T("File") : Extension.ToUpperInvariant();
    public string SizeLabel => Regular ? Files.Format(Size) : "—";
    public string DateLabel => Modified.ToLocalTime().ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture);
    public string Symbol => Folder ? "\uE8B7" : !Regular ? "\uE71B" : Extension switch {
        "jpg" or "png" or "gif" or "jpeg" or "bmp" or "webp" or "svg" => "\uEB9F",
        "zip" or "tar" or "gz" or "rar" or "7z" => "\uF012",
        "py" or "js" or "html" or "ts" or "cpp" or "cs" or "json" or "sh" => "\uE943",
        "mp4" or "avi" or "mov" or "mkv" => "\uE714",
        "mp3" or "wav" or "flac" => "\uE8D6", _ => "\uE8A5"
    };
    public string Tint => Folder ? "#E89C28" : Extension switch {
        "pdf" => "#EC6765", "xlsx" or "csv" or "xls" => "#16A47D",
        "png" or "jpg" or "jpeg" or "gif" or "svg" => "#9767D8",
        "zip" or "7z" or "gz" => "#B88455", _ => "#5572BD"
    };
    public static Entry From(string parent, ISftpFile item) => new(item.Name, Files.Child(parent, item.Name),
        item.IsDirectory && !item.IsSymbolicLink, item.IsRegularFile && !item.IsSymbolicLink, item.Length, item.LastWriteTimeUtc);
}

public static class Files
{
    public static string Format(long length)
    {
        double size = Math.Max(0, length);
        string[] units = ["B","KB","MB","GB","TB","PB"];
        int i = 0;
        while (size >= 1024 && i < units.Length-1) { size /= 1024; i++; }
        return $"{size:0.#} {units[i]}";
    }
    public static string Child(string parent, string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['/', '\0']) >= 0)
            throw new IOException(T("BadPath"));
        return parent.TrimEnd('/') + "/" + name;
    }
    public static string Up(string path)
    {
        var n = path.TrimEnd('/').LastIndexOf('/');
        return n <= 0 ? "/" : path[..n];
    }
    public static string LocalName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.EndsWith(' ') || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3])))
            throw new IOException(T("BadName", name));
        return name;
    }
    public static async Task<List<Entry>> List(SftpClient client, string path, CancellationToken token)
    {
        var entries = new List<Entry>();
        await foreach (var item in client.ListDirectoryAsync(path, token).ConfigureAwait(false))
        {
            if (item.Name is "." or "..") continue;
            entries.Add(Entry.From(path, item));
        }
        return entries.OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string Numbered(string name, bool folder, int i)
    {
        if (i == 0) return name;
        var ext = folder || name.LastIndexOf('.') <= 0 ? "" : Path.GetExtension(name);
        return name[..(name.Length-ext.Length)] + $" ({i})" + ext;
    }
}

public record Transfer(bool Upload, string[] Sources, string Destination);
public record Meter(string Name, int Index, int Count, long Done, long Total, int Skipped);
public record TransferResult(int Files, int Folders, int Skipped, int Renamed, string? LastDestination);

public sealed class Copier(SftpClient client, Action<Meter> update, CancellationToken token)
{
    sealed record Part(string From, string To, long Size, bool Directory);
    sealed class Reporter<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
    readonly List<Part> parts = new();
    readonly HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
    long total, done;
    int files, folders, skipped, renamed;
    string? lastDestination;

    async Task<string> Target(string dir, string name, bool folder, bool upload)
    {
        for (int i = 0; i <= 9999; i++)
        {
            token.ThrowIfCancellationRequested();
            var leaf = Files.Numbered(name, folder, i);
            var target = upload ? Files.Child(dir, leaf) : Path.Combine(dir, Files.LocalName(leaf));
            if (reserved.Contains(target)) continue;
            if (upload ? await client.ExistsAsync(target, token) : File.Exists(target) || Directory.Exists(target)) continue;
            reserved.Add(target);
            if (i > 0) renamed++;
            return target;
        }
        throw new IOException(T("NoName"));
    }

    async Task Collect(string from, string dir, bool upload, int depth, Entry? known = null)
    {
        token.ThrowIfCancellationRequested();
        if (depth > 128) throw new IOException(T("Depth"));
        bool folder;
        long size;
        string name;
        if (upload)
        {
            FileSystemInfo info = Directory.Exists(from) ? new DirectoryInfo(from) : new FileInfo(from);
            if (!info.Exists) throw new FileNotFoundException(from);
            if (info.LinkTarget != null) { skipped++; return; }
            name = info.Name;
            folder = info is DirectoryInfo;
            size = info is FileInfo f ? f.Length : 0;
            if (info.FullName == Path.GetPathRoot(info.FullName)) throw new IOException(T("Drive"));
        }
        else
        {
            var item = known ?? Entry.From(Files.Up(from), await client.GetAsync(from,token));
            if (!item.Regular && !item.Folder) { skipped++; return; }
            name = Files.LocalName(item.Name);
            folder = item.Folder;
            size = folder ? 0 : item.Size;
        }
        var to = await Target(dir, name, folder, upload);
        parts.Add(new(from,to,size,folder));
        if (!folder) { total = checked(total + size); return; }
        if (upload)
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(from))
                await Collect(child, to, true, depth+1);
        }
        else
        {
            foreach (var child in await Files.List(client,from,token))
                await Collect(child.Path, to, false, depth+1, child);
        }
    }

    public async Task<TransferResult> Run(Transfer job)
    {
        update(new(T("Listing"),0,0,0,0,0));
        foreach (string source in job.Sources) await Collect(source, job.Destination, job.Upload, 0);
        int count = parts.Count(p => !p.Directory);
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.Directory)
            {
                if (job.Upload) await client.CreateDirectoryAsync(part.To,token);
                else
                {
                    if (Path.Exists(part.To)) throw new IOException(T("Exists"));
                    Directory.CreateDirectory(part.To);
                }
                folders++;
            }
            else
            {
                void Report(long bytes) => update(new(Path.GetFileName(part.To), files+1, count, done+bytes, total, skipped));
                Report(0);
                if (job.Upload) await Upload(part, Report);
                else await Download(part, Report);
                Report(part.Size);
                done += part.Size;
                files++;
            }
            lastDestination = part.To;
        }
        return new(files, folders, skipped, renamed, lastDestination);
    }

    // A graceful EOF lets the SFTP server close the handle before removing
    // a cancelled upload, including on Windows servers that deny unlink-while-open.
    sealed class UploadSource(string path, CancellationToken stop) :
        FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.SequentialScan | FileOptions.Asynchronous)
    {
        public override int Read(byte[] buffer,int offset,int count)
            => stop.IsCancellationRequested ? 0 : base.Read(buffer,offset,count);
        public override int Read(Span<byte> buffer)
            => stop.IsCancellationRequested ? 0 : base.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            => stop.IsCancellationRequested ? Task.FromResult(0) : base.ReadAsync(buffer,offset,count,ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
            => stop.IsCancellationRequested ? ValueTask.FromResult(0) : base.ReadAsync(buffer,ct);
    }

    async Task Upload(Part p, Action<long> report)
    {
        using var input = new UploadSource(p.From,token);
        string temp = Files.Child(Files.Up(p.To), $".porta-{Guid.NewGuid():N}.part");
        if (input.Length != p.Size) throw new IOException(T("SourceChanged"));
        bool committed = false;
        try
        {
            await client.UploadFileAsync(input,temp,false,new Reporter<UploadFileProgressReport>(v=>report((long)v.TotalBytesUploaded)),CancellationToken.None);
            token.ThrowIfCancellationRequested();
            if ((await client.GetAttributesAsync(temp,token)).Size != p.Size) throw new IOException(T("SizeMismatch"));
            token.ThrowIfCancellationRequested();
            await client.RenameFileAsync(temp,p.To,CancellationToken.None);
            committed = true;
        }
        finally
        {
            if (!committed && client.IsConnected)
            {
                try { await client.DeleteFileAsync(temp,CancellationToken.None); } catch { /* interrupted connection */ }
            }
        }
    }

    async Task Download(Part p, Action<long> report)
    {
        string temp = Path.Combine(Path.GetDirectoryName(p.To)!, $".porta-{Guid.NewGuid():N}.part");
        var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous);
        try
        {
            using (stream)
            {
                await client.DownloadFileAsync(p.From,stream,new Reporter<DownloadFileProgressReport>(v=>report((long)v.TotalBytesDownloaded)),token);
                if (stream.Length != p.Size) throw new IOException(T("SizeMismatch"));
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,p.To,false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Renci.SshNet;
using DataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Porta;

[ComVisible(true), Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

[ComVisible(true), Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAsyncOperation
{
    void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool async);
    void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool async);
    void StartOperation(IntPtr context);
    void InOperation([MarshalAs(UnmanagedType.Bool)] out bool running);
    void EndOperation(int result, IntPtr context, uint effects);
}

// Shell virtual files. Explorer selects the destination and reads just the requested data.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ExplorerDrag : DataObject, IDropSource, IAsyncOperation
{
    [DllImport("ole32.dll")] static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)] DataObject data, IDropSource source, uint effect, out uint result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern ushort RegisterClipboardFormat(string format);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, nuint count);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll")] static extern int SHCreateStdEnumFmtEtc(uint count, [In] FORMATETC[] formats, out IEnumFORMATETC enumerator);

    public static readonly short Descriptor = (short)RegisterClipboardFormat("FileGroupDescriptorW");
    public static readonly short Contents = (short)RegisterClipboardFormat("FileContents");
    static readonly short Preferred = (short)RegisterClipboardFormat("Preferred DropEffect");
    static FORMATETC Format(short id, TYMED type, int index = -1) => new() {cfFormat=id, tymed=type, dwAspect=DVASPECT.DVASPECT_CONTENT, lindex=index};
    readonly Entry[] files;
    readonly SftpClient client;
    readonly Action<Meter> progress;
    readonly CancellationToken cancel;
    readonly long[] positions;
    readonly long total;
    long transferred;
    readonly List<RemoteStream> streams = new();
    volatile bool asynchronous = true, running;
    public TaskCompletionSource<int> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? Error { get; private set; }

    public ExplorerDrag(Entry[] entries, SftpClient session, Action<Meter> report, CancellationToken token)
    {
        if (entries.Length == 0 || entries.Any(x => !x.Regular)) throw new IOException(T("FolderButton"));
        foreach (var entry in entries) Files.LocalName(entry.Name);
        if (entries.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new IOException(T("CaseConflict"));
        files = entries;
        client = session;
        progress = report;
        cancel = token;
        total = entries.Sum(x => x.Size);
        positions = new long[entries.Length];
    }
    public Task<int> Start()
    {
        int hr = DoDragDrop(this,this,1,out uint effect);
        if (!running) EndOperation(hr, IntPtr.Zero, effect);
        return Finished.Task;
    }

    public int QueryContinueDrag(bool escape, uint keys) => escape || cancel.IsCancellationRequested ? 0x40101 : (keys&1) == 0 ? 0x40100 : 0;
    public int GiveFeedback(uint effect) => 0x40102;
    public void SetAsyncMode(bool async) => asynchronous = async;
    public void GetAsyncMode(out bool async) => async = asynchronous;
    public void StartOperation(IntPtr context) => running = true;
    public void InOperation(out bool active) => active = running;
    public void EndOperation(int result, IntPtr context, uint effects)
    {
        lock (streams)
        {
            if (Finished.Task.IsCompleted) return;
            foreach (var stream in streams) stream.Close();
            streams.Clear();
            Finished.TrySetResult(result < 0 ? result : effects == 0 ? 0 : 1);
            running = false;
        }
    }

    byte[] Describe()
    {
        // FILEGROUPDESCRIPTORW has one 592-byte FILEDESCRIPTORW per name.
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(files.Length);
        foreach (var file in files)
        {
            writer.Write(0x04 | 0x20 | 0x40 | 0x4000); // attributes, write time, length, progress
            writer.Write(new byte[32]);
            writer.Write(0x80);
            writer.Write(new byte[16]);
            writer.Write(file.Modified.ToFileTimeUtc());
            writer.Write((uint)(file.Size >> 32));
            writer.Write((uint)file.Size);
            var name = System.Text.Encoding.Unicode.GetBytes(file.Name);
            writer.Write(name);
            writer.Write(new byte[520-name.Length]);
        }
        return buffer.ToArray();
    }
    static STGMEDIUM Memory(byte[] bytes)
    {
        var handle = GlobalAlloc(0x42,(nuint)bytes.Length);
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) throw new OutOfMemoryException();
        try { Marshal.Copy(bytes,0,ptr,bytes.Length); }
        finally { GlobalUnlock(handle); }
        return new() { tymed=TYMED.TYMED_HGLOBAL, unionmember=handle };
    }
    public int QueryGetData(ref FORMATETC f)
    {
        if (f.dwAspect != DVASPECT.DVASPECT_CONTENT) return unchecked((int)0x8004006B);
        if ((f.cfFormat == Descriptor || f.cfFormat == Preferred) && f.tymed.HasFlag(TYMED.TYMED_HGLOBAL)) return 0;
        if (f.cfFormat == Contents && f.tymed.HasFlag(TYMED.TYMED_ISTREAM) && f.lindex >= -1 && f.lindex < files.Length) return 0;
        return unchecked((int)0x80040064);
    }
    public void GetData(ref FORMATETC f, out STGMEDIUM medium)
    {
        Marshal.ThrowExceptionForHR(QueryGetData(ref f));
        if (f.cfFormat == Descriptor) medium = Memory(Describe());
        else if (f.cfFormat == Preferred) medium = Memory(BitConverter.GetBytes(1));
        else
        {
            int index = Math.Max(0, f.lindex);
            var file = files[index];
            var stream = new RemoteStream(client,file,cancel,pos => {
                lock(positions)
                {
                    transferred+=pos-positions[index];
                    positions[index]=pos;
                    progress(new(file.Name,index+1,files.Length,transferred,total,0));
                }
            },ex => Error = ex);
            lock (streams)
            {
                if (Finished.Task.IsCompleted) throw new COMException(T("Ended"),unchecked((int)0x80004004));
                streams.Add(stream);
            }
            medium = new() { tymed=TYMED.TYMED_ISTREAM, unionmember=Marshal.GetComInterfaceForObject(stream,typeof(IStream)) };
        }
    }
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
        FORMATETC[] formats = [Format(Descriptor,TYMED.TYMED_HGLOBAL),Format(Contents,TYMED.TYMED_ISTREAM,0),Format(Preferred,TYMED.TYMED_HGLOBAL)];
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)formats.Length,formats,out var result));
        return result;
    }
    public void SetData(ref FORMATETC f, ref STGMEDIUM medium, bool release) { if(release) ReleaseStgMedium(ref medium); }
    public int GetCanonicalFormatEtc(ref FORMATETC f, out FORMATETC result) { result=default; return 0x40130; }
    public void GetDataHere(ref FORMATETC f, ref STGMEDIUM m) => throw new NotImplementedException();
    public int DAdvise(ref FORMATETC f, ADVF adv, IAdviseSink sink, out int cookie) { cookie = 0; return unchecked((int)0x80040003); }
    public void DUnadvise(int cookie) => throw new NotImplementedException();
    public int EnumDAdvise(out IEnumSTATDATA? data) { data=null; return unchecked((int)0x80040003); }
}

[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class RemoteStream(SftpClient client, Entry file, CancellationToken token, Action<long> progress, Action<Exception> failed) : IStream
{
    Stream? source;
    CancellationTokenSource? pump;
    // Stream sequential requests through a bounded pipe so network reads can
    // continue while Explorer writes its previous block. Seek falls back to SFTP.
    Stream Open()
    {
        if (pos!=0) return client.OpenRead(file.Path);
        var pipe=new System.IO.Pipelines.Pipe(new(pauseWriterThreshold:2*1024*1024, resumeWriterThreshold:1024*1024, useSynchronizationContext:false));
        pump=CancellationTokenSource.CreateLinkedTokenSource(token);
        var stop=pump.Token;
        _=Task.Run(async () =>
        {
            Exception? failure=null;
            try
            {
                await client.DownloadFileAsync(file.Path,pipe.Writer.AsStream(leaveOpen:true),stop);
            }
            catch(Exception ex) {failure=ex;}
            finally {await pipe.Writer.CompleteAsync(failure);}
        });
        return pipe.Reader.AsStream();
    }
    void Release()
    {
        pump?.Cancel();
        pump?.Dispose();
        pump=null;
        try {source?.Dispose();} catch { }
        source=null;
    }
    long pos;
    bool closed;
    readonly object gate = new();
    public void Close()
    {
        lock (gate) { closed = true; Release(); }
    }
    public void Read(byte[] pv, int cb, IntPtr pcbRead)
    {
        lock (gate)
        {
            int n = 0;
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, 0);
            try
            {
                token.ThrowIfCancellationRequested();
                if (closed) throw new ObjectDisposedException(file.Name);
                if (pos < file.Size && cb > 0)
                {
                    source ??= Open();
                    if (source.CanSeek && source.Position != pos) source.Seek(pos, SeekOrigin.Begin);
                    int count = (int)Math.Min(cb, file.Size-pos);
                    while(n < count)
                    {
                        token.ThrowIfCancellationRequested();
                        int read = source.Read(pv,n,Math.Min(262144,count-n));
                        if (read == 0) throw new EndOfStreamException(T("RemoteChanged"));
                        n += read; pos += read;
                        progress(pos);
                    }
                    if (pos == file.Size) Release();
                }
                if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead,n);
            }
            catch(Exception ex)
            {
                failed(ex);
                throw new COMException(ex.Message,unchecked((int)0x8003001E));
            }
        }
    }
    public void Stat(out STATSTG stat, int flags) => stat = new() { type=2, cbSize=file.Size, pwcsName=(flags & 1)==0 ? file.Name : null! };
    public void Seek(long offset,int origin,IntPtr result)
    {
        lock (gate)
        {
            var next=checked(offset+(origin switch { 0=>0L,1=>pos,2=>file.Size,_=>throw new ArgumentException() }));
            if(next<0) throw new ArgumentOutOfRangeException();
            if (next!=pos && pump!=null) Release();
            pos=next;
            if (result!=IntPtr.Zero) Marshal.WriteInt64(result,pos);
        }
    }
    public void CopyTo(IStream other,long count,IntPtr read,IntPtr written)
    {
        byte[] buffer=new byte[131072];
        IntPtr size=Marshal.AllocCoTaskMem(4);
        long done=0;
        try
        {
            while(done<count)
            {
                Read(buffer,(int)Math.Min(count-done,buffer.Length),size);
                int n=Marshal.ReadInt32(size);
                if(n==0) break;
                other.Write(buffer,n,size);
                if(Marshal.ReadInt32(size)!=n) throw new IOException(T("WriteError"));
                done+=n;
            }
            if(read!=IntPtr.Zero) Marshal.WriteInt64(read,done);
            if(written!=IntPtr.Zero) Marshal.WriteInt64(written,done);
        }
        finally { Marshal.FreeCoTaskMem(size); }
    }
    public void Commit(int flags) { }
    public void Write(byte[] pv,int cb,IntPtr pc) => throw new NotSupportedException();
    public void SetSize(long size) => throw new NotSupportedException();
    public void Revert() => throw new NotImplementedException();
    public void LockRegion(long a,long b,int c) => throw new NotImplementedException();
    public void UnlockRegion(long a,long b,int c) => throw new NotImplementedException();
    public void Clone(out IStream stream) => throw new NotImplementedException();
}

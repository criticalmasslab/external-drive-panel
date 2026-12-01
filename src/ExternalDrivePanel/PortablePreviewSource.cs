using System.IO;

namespace ExternalDrivePanel;

internal sealed class PortablePreviewSource(IPortableMediaSource source) : IPortableMediaSource
{
    public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => source.GetDevicesAsync(c);
    public Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => source.ReadPageAsync(d, p, o, c);
    public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => source.ReadThumbnailAsync(i, c);
    public Task<long> CopyToAsync(PortableMediaItem i, Stream destination, IProgress<long>? p, CancellationToken c) => source.CopyToAsync(i, new LimitedWriteStream(destination), p, c);
    private sealed class LimitedWriteStream(Stream target) : Stream
    {
        private long _written;
        public override void Write(byte[] b, int o, int n) { if (_written + n > PortableMediaPolicy.PreviewLimit) throw new IOException("Preview exceeds 64 MiB."); target.Write(b, o, n); _written += n; }
        public override void Flush() => target.Flush(); public override bool CanWrite => true; public override bool CanRead => false; public override bool CanSeek => false;
        public override long Length => _written; public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int n) => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException();
    }
}

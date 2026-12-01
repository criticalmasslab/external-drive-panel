using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ExternalDrivePanel;

public enum PortableConflictChoice { KeepBoth, Skip, Cancel }
public sealed record PortableTransferProgress(string Name, long Bytes, long? Total, int Completed);
public sealed record PortableTransferResult(string Name, string? Destination, long Bytes, string? Sha256, string Status, string? Error, string? FormatNote = null);
public sealed record PortableTransferSummary(int Copied, int Skipped, int Failed, bool Cancelled, IReadOnlyList<PortableTransferResult> Results, int OmittedResults);

public sealed class PortableMediaTransfer(IPortableMediaSource source)
{
    public static string SafeName(string name)
    {
        // A device filename is untrusted, including Windows path separators, ADS and DOS names.
        var clean = new string(name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (clean.Length == 0 || clean is "." or "..") clean = "media";
        if (Regex.IsMatch(clean.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase)) clean = "_" + clean;
        if (clean.Length > 160) clean = clean[..140] + Path.GetExtension(clean)[..Math.Min(Path.GetExtension(clean).Length, 20)];
        return clean;
    }
    public static string DescribeFormat(string name, ReadOnlySpan<byte> header)
    {
        var detected = header.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) ? "JPEG"
            : header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "PNG"
            : header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8)
                ? "ISO BMFF / " + System.Text.Encoding.ASCII.GetString(header[8..12]) : "—";
        return Localization.Format("이름 확장자 {0} / 데이터 헤더 {1}. 장치 전송 변환 및 iPhone 원본과의 동일 여부는 미확인.", Path.GetExtension(name), detected);
    }
    public async Task<PortableTransferSummary> CopyAsync(IReadOnlyList<PortableMediaItem> selected, string destination,
        PortableConflictChoice conflict, IProgress<PortableTransferProgress>? progress, CancellationToken cancellation)
    {
        destination = Path.GetFullPath(destination);
        using var operation = FileOperationRegistry.Begin([destination]);
        Directory.CreateDirectory(destination);
        var results = new List<PortableTransferResult>(); int copied = 0, skipped = 0, failed = 0, omitted = 0; bool cancelled = false;
        void Record(PortableTransferResult r) { if (results.Count < 1000) results.Add(r); else omitted++; }
        try
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in selected) await CopyItem(item, destination, 0);
            async Task CopyItem(PortableMediaItem item, string directory, int depth)
            {
                cancellation.ThrowIfCancellationRequested();
                if (depth > 64 || visited.Count > 100_000) throw new IOException(Localization.T("장치 폴더 탐색 제한에 도달했습니다. 더 작은 폴더 단위로 복사해주세요."));
                if (!visited.Add(item.DeviceId + "\0" + item.Id)) return;
                if (item.IsFolder)
                {
                    // Never merge a device folder into an existing user directory or follow its reparse point.
                    var folder = UniquePath(directory, SafeName(item.Name), true);
                    Directory.CreateDirectory(folder);
                    try
                    {
                        var offset = 0;
                        await using var reader = await PortableFolderReader.OpenAsync(source, item.DeviceId, item.Id, item.PerformanceOperation, cancellation);
                        do
                        {
                            var page = await reader.ReadNextAsync(PortableMediaPolicy.PageSize, cancellation);
                            if (page.UnreadableItems > 0) { failed += page.UnreadableItems; Record(new(item.Name, folder, 0, null, "Failed", Localization.T("일부 장치 항목의 정보를 읽지 못했습니다."))); }
                            foreach (var child in page.Items) await CopyItem(child, folder, depth + 1);
                            if (!page.HasMore) break;
                            if (page.NextOffset <= offset) throw new InvalidDataException("Non-advancing device page.");
                            offset = page.NextOffset;
                        } while (true);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                    { failed++; Record(new(item.Name, folder, 0, null, "Failed", PortableMediaPolicy.AccessError(ex))); }
                    return;
                }
                if (!PortableMediaPolicy.IsMedia(item.Name)) return;
                string? partial = null; var partialOwned = false;
                try
                {
                    var target = Path.Combine(directory, SafeName(item.Name));
                    if (File.Exists(target) || Directory.Exists(target))
                    {
                        if (conflict == PortableConflictChoice.Cancel) throw new OperationCanceledException(cancellation);
                        if (conflict == PortableConflictChoice.Skip) { skipped++; Record(new(item.Name, target, 0, null, "Skipped", null)); return; }
                        target = UniquePath(directory, SafeName(item.Name), false);
                    }
                    CheckSpace(directory, item.Size);
                    partial = Path.Combine(directory, ".edp-" + Guid.NewGuid().ToString("N") + ".partial");
                    long count; string hash; string format;
                    using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.SequentialScan))
                    using (var hashing = new HashingWriteStream(file))
                    {
                        partialOwned = true;
                        var lastUpdate = Environment.TickCount64;
                        var bytes = new InlineProgress<long>(value =>
                        {
                            if (Environment.TickCount64 - lastUpdate < 100) return;
                            lastUpdate = Environment.TickCount64; progress?.Report(new(item.Name, value, item.Size, copied));
                        });
                        count = await source.CopyToAsync(item, hashing, bytes, cancellation);
                        if (count != hashing.Bytes || item.Size is { } expected && expected != count)
                            throw new InvalidDataException(Localization.T("장치 제공 크기와 전송 크기가 다릅니다. 불완전 전송 또는 장치 변환 여부를 확인해주세요."));
                        hash = hashing.Hash(); format = DescribeFormat(item.Name, hashing.Header); file.Flush(true);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    var verifyStarted = PortablePerformance.Timestamp();
                    try
                    {
                        using var check = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
                        var actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancellation));
                        if (hash != actual) throw new InvalidDataException(Localization.T("복사본 SHA-256 검증에 실패했습니다."));
                    }
                    finally { PortablePerformance.Record(PortableStage.TransferVerify, verifyStarted, item.PerformanceOperation, bytes: count); }
                    cancellation.ThrowIfCancellationRequested();
                    // No overwrite: even a destination created during transfer remains intact.
                    if (File.Exists(target) || Directory.Exists(target))
                    {
                        if (conflict == PortableConflictChoice.Skip) { skipped++; Record(new(item.Name, target, 0, null, "Skipped", null)); return; }
                        if (conflict == PortableConflictChoice.Cancel) throw new OperationCanceledException(cancellation);
                        target = UniquePath(directory, SafeName(item.Name), false);
                    }
                    File.Move(partial, target); partial = null;
                    copied++; Record(new(item.Name, target, count, hash, "Verified", null, format));
                    progress?.Report(new(item.Name, count, item.Size, copied));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                { failed++; Record(new(item.Name, null, 0, null, "Failed", ex is InvalidDataException ? ex.Message : PortableMediaPolicy.AccessError(ex))); }
                finally
                {
                    if (partial is not null && partialOwned)
                    {
                        try { File.Delete(partial); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { failed++; Record(new(item.Name, partial, 0, null, "CleanupFailed", Localization.T("목적지의 미완료 임시 파일을 정리하지 못했습니다."))); }
                    }
                }
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        return new(copied, skipped, failed, cancelled, results, omitted);
    }
    private static void CheckSpace(string destination, long? expected)
    {
        if (expected is not > 0) return;
        var root = Path.GetPathRoot(destination);
        if (root is null || root.StartsWith(@"\\")) return;
        if (new DriveInfo(root).AvailableFreeSpace < expected) throw new IOException(Localization.T("저장 공간이 부족합니다."));
    }
    private static string UniquePath(string directory, string name, bool folder)
    {
        var stem = folder ? name : Path.GetFileNameWithoutExtension(name); var ext = folder ? "" : Path.GetExtension(name);
        for (var i = 0; i < 100_000; i++)
        {
            var path = Path.Combine(directory, i == 0 ? name : $"{stem} ({i}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
        throw new IOException("Too many filename collisions.");
    }
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
    private sealed class HashingWriteStream(Stream target) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _header = new byte[32]; private int _headerCount;
        public ReadOnlySpan<byte> Header => _header.AsSpan(0, _headerCount);
        public long Bytes { get; private set; }
        public string Hash() => Convert.ToHexString(_hash.GetHashAndReset());
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            target.Write(buffer); _hash.AppendData(buffer); Bytes += buffer.Length;
            var count = Math.Min(buffer.Length, _header.Length - _headerCount);
            buffer[..count].CopyTo(_header.AsSpan(_headerCount)); _headerCount += count;
        }
        public override void Flush() => target.Flush();
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => Bytes; public override long Position { get => Bytes; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
    }
}

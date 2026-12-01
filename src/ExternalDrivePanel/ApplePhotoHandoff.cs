using System.Diagnostics;
using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ExternalDrivePanel;

public sealed record ApplePhotoApps(string? ICloudLaunch, string? DevicesLaunch, string? PhotosFolder, string? DetectionError);
public static class ApplePhotoHandoff
{
    public const string ICloudGuide = "https://support.apple.com/guide/icloud-windows/add-photos-and-videos-icw2c68705cc/icloud";
    public const string DevicesGuide = "https://support.apple.com/guide/devices-windows/sync-photos-mchl4af095d3/windows";
    public static Task<ApplePhotoApps> DetectAsync() => Task.Run(() =>
    {
        string? cloud = null, devices = null, error = null;
        try
        {
            foreach (var package in new Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
            {
                if (package.Id.Name is not ("AppleInc.iCloud" or "AppleInc.AppleDevices")) continue;
                var manifest = XDocument.Load(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml"));
                var id = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application")?.Attribute("Id")?.Value;
                if (id is null) continue;
                var launch = "shell:AppsFolder\\" + package.Id.FamilyName + "!" + id;
                if (package.Id.Name == "AppleInc.iCloud") cloud = launch; else devices = launch;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        { error = $"0x{ex.HResult:X8}"; }
        foreach (var registry in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\iCloud.exe");
            if (cloud is null && key?.GetValue("") is string path && File.Exists(path.Trim('"'))) cloud = path.Trim('"');
        }
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iCloud Photos", "Photos");
        return new ApplePhotoApps(cloud, devices, Directory.Exists(folder) ? folder : null, error);
    });
    public static void Open(string target)
    {
        if (target.StartsWith("shell:AppsFolder\\", StringComparison.Ordinal))
        { var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false }; start.ArgumentList.Add(target); Process.Start(start); }
        else ShellActions.OpenFile(target);
    }
    public static async Task<PortableTransferSummary> PrepareAsync(IReadOnlyList<string> paths, string destination,
        IProgress<PortableTransferProgress>? progress, CancellationToken cancellation)
    {
        var items = paths.Select(path =>
        {
            var file = new FileInfo(path);
            if (!file.Exists || !PortableMediaPolicy.IsMedia(file.Name)) throw new IOException(Localization.T("사진·동영상 파일만 준비할 수 있습니다."));
            return new PortableMediaItem("local-preparation", file.FullName, "", file.Name, false, file.Length, file.LastWriteTime);
        }).ToArray();
        using var operation = FileOperationRegistry.Begin(paths.Append(destination));
        return await new PortableMediaTransfer(new LocalPreparationSource()).CopyAsync(items, destination, PortableConflictChoice.KeepBoth, progress, cancellation);
    }
    private sealed class LocalPreparationSource : IPortableMediaSource
    {
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken cancellation = default) => throw new NotSupportedException();
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => throw new NotSupportedException();
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => throw new NotSupportedException();
        public async Task<long> CopyToAsync(PortableMediaItem item, Stream destination, IProgress<long>? progress, CancellationToken cancellation)
        {
            using var input = new FileStream(item.Id, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
            var buffer = new byte[128 * 1024]; long total = 0; int n;
            while ((n = await input.ReadAsync(buffer, cancellation)) != 0)
            { cancellation.ThrowIfCancellationRequested(); await destination.WriteAsync(buffer.AsMemory(0, n), cancellation); total += n; progress?.Report(total); }
            return total;
        }
    }
}

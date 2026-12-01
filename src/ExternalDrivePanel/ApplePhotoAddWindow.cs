using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ExternalDrivePanel;

/// <summary>Prepares local copies and hands off to official apps. Never changes sync settings or a library.</summary>
public sealed class ApplePhotoAddWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
    private readonly StackPanel _actions = new();
    private readonly Button _cancel;
    private ApplePhotoApps? _apps;
    private CancellationTokenSource? _work;
    public ApplePhotoAddWindow()
    {
        Title = Localization.T("iPhone에 사진 추가 준비"); Width = 600; Height = 560; MinWidth = 440; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = System.Windows.Media.Brushes.WhiteSmoke;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/ExternalDrivePanel;component/SettingsChrome.xaml", UriKind.Relative) });
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = Localization.T("사진 추가는 Apple 공식 앱에서 마무리합니다"), FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Margin = new Thickness(0, 12, 0, 8), TextWrapping = TextWrapping.Wrap,
            Text = Localization.T("1. 사진·동영상을 원하는 드라이브의 새 준비 폴더에 복사합니다.\n2. iCloud: 준비한 파일을 탐색기의 iCloud 사진으로 직접 끌어넣습니다.\n3. Apple 기기: 기기 → 사진에서 준비 폴더를 선택하고 직접 적용합니다.\n\niCloud 사진이 켜져 있으면 Apple 기기의 사진 동기화를 사용할 수 없습니다. 설정을 자동 변경하지 않습니다. 동기화 폴더나 선택을 변경하면 기존 동기화 사진이 기기에서 제거될 수 있습니다.") });
        Button Add(string text, Action action)
        { var button = new Button { Content = Localization.T(text), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) }; button.Click += (_, _) => { try { action(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { _status.Text = PortableMediaPolicy.AccessError(ex); } }; _actions.Children.Add(button); return button; }
        Add("사진 선택·동기화 폴더 준비…", async () => await PrepareAsync());
        Add("iCloud 앱 / 사진 폴더 열기", () => OpenInstalled(_apps?.PhotosFolder ?? _apps?.ICloudLaunch, ApplePhotoHandoff.ICloudGuide));
        Add("Apple 기기 앱 열기", () => OpenInstalled(_apps?.DevicesLaunch, ApplePhotoHandoff.DevicesGuide));
        Add("iCloud 공식 안내", () => ApplePhotoHandoff.Open(ApplePhotoHandoff.ICloudGuide));
        Add("Apple 기기 사진 동기화 안내", () => ApplePhotoHandoff.Open(ApplePhotoHandoff.DevicesGuide));
        panel.Children.Add(_actions); panel.Children.Add(_status);
        _cancel = new Button { Content = Localization.T("작업 취소"), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
        _cancel.Click += (_, _) => _work?.Cancel(); panel.Children.Add(_cancel);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Closing += (_, e) => { if (_work is not null) { _work.Cancel(); e.Cancel = true; _status.Text = Localization.T("작업 취소를 기다리는 중입니다. 정리 후 닫아주세요."); } };
    }
    public async Task InitializeAsync()
    {
        _apps = await ApplePhotoHandoff.DetectAsync();
        _status.Text = Localization.Format("설치 탐지: iCloud {0} / Apple 기기 {1}. 로그인·사진 기능 활성화·동기화 완료는 확인하지 않았습니다.",
            _apps.ICloudLaunch is not null ? Localization.T("발견") : Localization.T("미확인"), _apps.DevicesLaunch is not null ? Localization.T("발견") : Localization.T("미확인"));
    }
    private void OpenInstalled(string? launch, string guide)
    {
        if (launch is null) { _status.Text = Localization.T("설치 또는 사진 폴더를 확인하지 못했습니다. 공식 안내에서 설치·로그인·사진 기능을 확인해주세요."); ApplePhotoHandoff.Open(guide); }
        else ApplePhotoHandoff.Open(launch);
    }
    private async Task PrepareAsync()
    {
        if (_work is not null) return;
        var files = new OpenFileDialog { Multiselect = true, Title = Localization.T("추가할 사진·동영상 선택"), Filter = "Photo / Video|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.mov;*.mp4;*.m4v;*.gif;*.tif;*.tiff;*.dng" };
        if (files.ShowDialog(this) != true) return;
        var folder = new OpenFolderDialog { Title = Localization.T("준비 폴더를 만들 PC 또는 외장 드라이브 선택") };
        if (folder.ShowDialog(this) != true) return;
        // A new child directory avoids merging into a library or a previously synced folder.
        var target = Path.Combine(folder.FolderName, "iPhone-sync-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        _work = new(); _actions.IsEnabled = false; _cancel.IsEnabled = true;
        try
        {
            var progress = new Progress<PortableTransferProgress>(p => _status.Text = $"{p.Name} · {p.Bytes:N0} B");
            var result = await ApplePhotoHandoff.PrepareAsync(files.FileNames, target, progress, _work.Token);
            _status.Text = Localization.Format("동기화 준비: 검증 {0}개 / 실패 {1}개 / 취소 {2}\n폴더: {3}\n아직 iPhone에 추가하거나 iCloud에 업로드하지 않았습니다. 공식 앱에서 직접 완료하고 기기에서 확인해주세요.", result.Copied, result.Failed, result.Cancelled, target);
            if (result.Copied > 0) ShellActions.OpenInExplorer(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { _status.Text = PortableMediaPolicy.AccessError(ex); }
        finally { _work.Dispose(); _work = null; _actions.IsEnabled = true; _cancel.IsEnabled = false; }
    }
}
